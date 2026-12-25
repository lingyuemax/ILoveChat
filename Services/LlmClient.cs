using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LiteAIChat.Models;

namespace LiteAIChat.Services
{
    public class LlmClient
    {
        private static readonly HttpClient Http = new HttpClient
        {
            Timeout = TimeSpan.FromMinutes(5)
        };

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        public static string GetDefaultAppendPath(ProtocolType protocol, string model)
        {
            var safeModel = string.IsNullOrWhiteSpace(model) ? "{model}" : Uri.EscapeDataString(model.Trim());
            return protocol switch
            {
                ProtocolType.OpenAI => "/chat/completions",
                ProtocolType.Gemini => $"/models/{safeModel}:streamGenerateContent?alt=sse",
                ProtocolType.Claude => "/messages",
                _ => "/chat/completions"
            };
        }

        public static string BuildEndpointUrl(AppSettings settings)
        {
            var baseUrl = (settings.BaseUrl ?? "").Trim().TrimEnd('/');
            var model = (settings.Model ?? "").Trim();

            string append;
            if (!string.IsNullOrWhiteSpace(settings.CustomAppendPath))
            {
                append = settings.CustomAppendPath.Trim()
                    .Replace("{model}", Uri.EscapeDataString(model));
                if (!append.StartsWith("/"))
                    append = "/" + append;
            }
            else
            {
                append = GetDefaultAppendPath(settings.Protocol, model);
            }

            return baseUrl + append;
        }

        public async Task StreamChatAsync(
            AppSettings settings,
            IReadOnlyList<ChatMessage> history,
            bool enableThinking,
            Action<string> onDelta,
            Action<string> onReasoning,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(settings.BaseUrl))
                throw new InvalidOperationException(Loc.T("请求路径不能为空", "Base URL cannot be empty"));
            if (string.IsNullOrWhiteSpace(settings.ApiKey))
                throw new InvalidOperationException(Loc.T("密钥不能为空", "API Key cannot be empty"));
            if (string.IsNullOrWhiteSpace(settings.Model))
                throw new InvalidOperationException(Loc.T("模型名称不能为空", "Model name cannot be empty"));

            var url = BuildEndpointUrl(settings);
            bool wantsExtras = enableThinking
                || (settings.Protocol == ProtocolType.OpenAI && IsDeepSeekLike(settings));

            for (int attempt = 0; attempt < 2; attempt++)
            {
                bool allowExtras = attempt == 0 && wantsExtras;
                var payload = BuildRequestPayload(settings, history, enableThinking, allowExtras);

                using var request = new HttpRequestMessage(HttpMethod.Post, url)
                {
                    Content = new StringContent(payload, Encoding.UTF8, "application/json")
                };

                ApplyAuthHeaders(request, settings);

                using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    var errBody = await response.Content.ReadAsStringAsync();
                    // Provider may reject thinking extensions; retry once as a plain request.
                    if (attempt == 0 && allowExtras && response.StatusCode == HttpStatusCode.BadRequest)
                        continue;
                    throw new HttpRequestException($"HTTP {(int)response.StatusCode}: {ExtractErrorMessage(errBody)}");
                }

                var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
                using var stream = await response.Content.ReadAsStreamAsync();
                using var reader = new StreamReader(stream, Encoding.UTF8);

                if (mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase))
                {
                    await ReadSseStreamAsync(reader, settings.Protocol, onDelta, onReasoning, ct);
                    return;
                }

                // Sniff first non-empty line in case relay omits text/event-stream header or returns plain JSON.
                var nonSseBuffer = new StringBuilder();
                string line;
                bool isSse = false;

                while ((line = await reader.ReadLineAsync()) != null)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!isSse && string.IsNullOrWhiteSpace(line) && nonSseBuffer.Length == 0)
                        continue;

                    if (!isSse && (line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                                || line.StartsWith("event:", StringComparison.OrdinalIgnoreCase)))
                    {
                        isSse = true;
                        ProcessSseLine(line, settings.Protocol, onDelta, onReasoning);
                        await ReadSseStreamAsync(reader, settings.Protocol, onDelta, onReasoning, ct);
                        return;
                    }

                    nonSseBuffer.AppendLine(line);
                }

                var fullText = nonSseBuffer.ToString().Trim();
                if (!string.IsNullOrEmpty(fullText))
                {
                    var extracted = ExtractNonStream(fullText, settings.Protocol);
                    if (!string.IsNullOrEmpty(extracted.Content))
                        onDelta(extracted.Content);
                    if (!string.IsNullOrEmpty(extracted.Reasoning))
                        onReasoning(extracted.Reasoning);
                }
                return;
            }
        }

        private static bool IsDeepSeekLike(AppSettings settings)
        {
            var baseUrl = settings.BaseUrl ?? "";
            var model = settings.Model ?? "";
            return baseUrl.IndexOf("deepseek", StringComparison.OrdinalIgnoreCase) >= 0
                || model.IndexOf("deepseek", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void ApplyAuthHeaders(HttpRequestMessage request, AppSettings settings)
        {
            var key = settings.ApiKey.Trim();
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            switch (settings.Protocol)
            {
                case ProtocolType.OpenAI:
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    break;
                case ProtocolType.Gemini:
                    request.Headers.TryAddWithoutValidation("x-goog-api-key", key);
                    if (!settings.BaseUrl.Contains("googleapis.com", StringComparison.OrdinalIgnoreCase))
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
                    break;
                case ProtocolType.Claude:
                    request.Headers.TryAddWithoutValidation("x-api-key", key);
                    request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
                    break;
            }
        }

        private static string BuildRequestPayload(
            AppSettings settings,
            IReadOnlyList<ChatMessage> history,
            bool enableThinking,
            bool allowExtras)
        {
            var systemText = settings.EnableSystemPrompt && !string.IsNullOrWhiteSpace(settings.SystemPrompt)
                ? settings.SystemPrompt.Trim()
                : "";
            var hasSystem = systemText.Length > 0;
            var model = settings.Model.Trim();

            switch (settings.Protocol)
            {
                case ProtocolType.OpenAI:
                {
                    var messages = new List<Dictionary<string, object>>();
                    if (hasSystem)
                    {
                        messages.Add(new Dictionary<string, object>
                        {
                            ["role"] = "system",
                            ["content"] = systemText
                        });
                    }
                    foreach (var msg in history)
                    {
                        if (!ShouldIncludeMessage(msg)) continue;
                        messages.Add(new Dictionary<string, object>
                        {
                            ["role"] = msg.Role == "user" ? "user" : "assistant",
                            ["content"] = BuildOpenAiContent(msg)
                        });
                    }
                    var body = new Dictionary<string, object>
                    {
                        ["model"] = model,
                        ["stream"] = true,
                        ["messages"] = messages
                    };
                    if (allowExtras && (enableThinking || IsDeepSeekLike(settings)))
                    {
                        // DeepSeek chat completions: thinking switch.
                        body["thinking"] = new Dictionary<string, object>
                        {
                            ["type"] = enableThinking ? "enabled" : "disabled"
                        };
                    }
                    return JsonSerializer.Serialize(body, JsonOptions);
                }

                case ProtocolType.Gemini:
                {
                    var contents = new List<Dictionary<string, object>>();
                    foreach (var msg in history)
                    {
                        if (!ShouldIncludeMessage(msg)) continue;
                        contents.Add(new Dictionary<string, object>
                        {
                            ["role"] = msg.Role == "user" ? "user" : "model",
                            ["parts"] = BuildGeminiParts(msg)
                        });
                    }
                    var body = new Dictionary<string, object>
                    {
                        ["contents"] = contents
                    };
                    if (hasSystem)
                    {
                        body["systemInstruction"] = new Dictionary<string, object>
                        {
                            ["parts"] = new[] { new Dictionary<string, object> { ["text"] = systemText } }
                        };
                    }
                    if (allowExtras && enableThinking)
                    {
                        body["generationConfig"] = new Dictionary<string, object>
                        {
                            ["thinkingConfig"] = new Dictionary<string, object> { ["includeThoughts"] = true }
                        };
                    }
                    return JsonSerializer.Serialize(body, JsonOptions);
                }

                case ProtocolType.Claude:
                {
                    var messages = new List<Dictionary<string, object>>();
                    foreach (var msg in history)
                    {
                        if (!ShouldIncludeMessage(msg)) continue;
                        messages.Add(new Dictionary<string, object>
                        {
                            ["role"] = msg.Role == "user" ? "user" : "assistant",
                            ["content"] = BuildClaudeContent(msg)
                        });
                    }
                    var body = new Dictionary<string, object>
                    {
                        ["model"] = model,
                        ["max_tokens"] = allowExtras && enableThinking ? 8192 : 4096,
                        ["stream"] = true,
                        ["messages"] = messages
                    };
                    if (hasSystem)
                    {
                        body["system"] = systemText;
                    }
                    if (allowExtras && enableThinking)
                    {
                        body["thinking"] = new Dictionary<string, object>
                        {
                            ["type"] = "enabled",
                            ["budget_tokens"] = 4096
                        };
                    }
                    return JsonSerializer.Serialize(body, JsonOptions);
                }

                default:
                    throw new NotSupportedException(Loc.T("不支持的协议类型", "Unsupported protocol type"));
            }
        }

        private static bool ShouldIncludeMessage(ChatMessage msg)
        {
            if (msg.IsError) return false;
            return !string.IsNullOrWhiteSpace(msg.Content) || (msg.Attachments != null && msg.Attachments.Count > 0);
        }

        private static string BuildCombinedText(ChatMessage msg)
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(msg.Content))
            {
                sb.Append(msg.Content);
            }

            if (msg.Attachments != null)
            {
                foreach (var att in msg.Attachments)
                {
                    if (att.IsImage) continue;
                    if (sb.Length > 0) sb.AppendLine().AppendLine();
                    sb.Append(Loc.T("[文件：", "[File: ")).Append(att.FileName).AppendLine("]");
                    sb.AppendLine("```");
                    sb.AppendLine(att.TextContent ?? "");
                    sb.Append("```");
                }
            }

            return sb.ToString();
        }

        private static List<ChatAttachment> GetImageAttachments(ChatMessage msg)
        {
            var images = new List<ChatAttachment>();
            if (msg.Attachments == null) return images;
            foreach (var att in msg.Attachments)
            {
                if (att.IsImage && !string.IsNullOrEmpty(att.Base64Data))
                    images.Add(att);
            }
            return images;
        }

        private static object BuildOpenAiContent(ChatMessage msg)
        {
            var text = BuildCombinedText(msg);
            var images = GetImageAttachments(msg);
            if (images.Count == 0) return text;

            var parts = new List<Dictionary<string, object>>();
            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["text"] = text
                });
            }
            foreach (var img in images)
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["type"] = "image_url",
                    ["image_url"] = new Dictionary<string, object>
                    {
                        ["url"] = $"data:{img.MimeType};base64,{img.Base64Data}"
                    }
                });
            }
            return parts;
        }

        private static List<Dictionary<string, object>> BuildGeminiParts(ChatMessage msg)
        {
            var text = BuildCombinedText(msg);
            var images = GetImageAttachments(msg);
            var parts = new List<Dictionary<string, object>>();

            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add(new Dictionary<string, object> { ["text"] = text });
            }
            foreach (var img in images)
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["inlineData"] = new Dictionary<string, object>
                    {
                        ["mimeType"] = img.MimeType,
                        ["data"] = img.Base64Data
                    }
                });
            }
            return parts;
        }

        private static object BuildClaudeContent(ChatMessage msg)
        {
            var text = BuildCombinedText(msg);
            var images = GetImageAttachments(msg);
            if (images.Count == 0) return text;

            var parts = new List<Dictionary<string, object>>();
            foreach (var img in images)
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["type"] = "image",
                    ["source"] = new Dictionary<string, object>
                    {
                        ["type"] = "base64",
                        ["media_type"] = img.MimeType,
                        ["data"] = img.Base64Data
                    }
                });
            }
            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add(new Dictionary<string, object>
                {
                    ["type"] = "text",
                    ["text"] = text
                });
            }
            return parts;
        }

        private struct DeltaResult
        {
            public string Content;
            public string Reasoning;
        }

        private static async Task ReadSseStreamAsync(
            StreamReader reader,
            ProtocolType protocol,
            Action<string> onDelta,
            Action<string> onReasoning,
            CancellationToken ct)
        {
            string line;
            while ((line = await reader.ReadLineAsync()) != null)
            {
                ct.ThrowIfCancellationRequested();
                ProcessSseLine(line, protocol, onDelta, onReasoning);
            }
        }

        private static void ProcessSseLine(string line, ProtocolType protocol, Action<string> onDelta, Action<string> onReasoning)
        {
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return;

            var data = line.Substring(5).Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]")
                return;

            try
            {
                using var doc = JsonDocument.Parse(data);
                var delta = ExtractDelta(doc.RootElement, protocol);
                if (!string.IsNullOrEmpty(delta.Content))
                    onDelta(delta.Content);
                if (!string.IsNullOrEmpty(delta.Reasoning))
                    onReasoning(delta.Reasoning);
            }
            catch
            {
                // Ignore partial/keepalive JSON frames.
            }
        }

        private static DeltaResult ExtractDelta(JsonElement root, ProtocolType protocol)
        {
            var result = new DeltaResult();
            switch (protocol)
            {
                case ProtocolType.OpenAI:
                {
                    if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                    {
                        var first = choices[0];
                        JsonElement container;
                        if (first.TryGetProperty("delta", out var delta)) container = delta;
                        else if (first.TryGetProperty("message", out var message)) container = message;
                        else return result;

                        if (container.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.String)
                            result.Content = content.GetString();
                        if (container.TryGetProperty("reasoning_content", out var reasoning) && reasoning.ValueKind == JsonValueKind.String)
                            result.Reasoning = reasoning.GetString();
                        else if (container.TryGetProperty("reasoning", out var reasoning2) && reasoning2.ValueKind == JsonValueKind.String)
                            result.Reasoning = reasoning2.GetString();
                    }
                    return result;
                }

                case ProtocolType.Gemini:
                {
                    if (root.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
                    {
                        var first = candidates[0];
                        if (first.TryGetProperty("content", out var content)
                            && content.TryGetProperty("parts", out var parts))
                        {
                            var contentSb = new StringBuilder();
                            var reasoningSb = new StringBuilder();
                            foreach (var part in parts.EnumerateArray())
                            {
                                if (!part.TryGetProperty("text", out var text) || text.ValueKind != JsonValueKind.String)
                                    continue;
                                bool isThought = part.TryGetProperty("thought", out var thought)
                                    && thought.ValueKind == JsonValueKind.True;
                                if (isThought) reasoningSb.Append(text.GetString());
                                else contentSb.Append(text.GetString());
                            }
                            result.Content = contentSb.ToString();
                            result.Reasoning = reasoningSb.ToString();
                        }
                    }
                    return result;
                }

                case ProtocolType.Claude:
                {
                    if (root.TryGetProperty("type", out var typeProp) && typeProp.ValueKind == JsonValueKind.String)
                    {
                        var evtType = typeProp.GetString();
                        if (evtType == "content_block_delta"
                            && root.TryGetProperty("delta", out var delta))
                        {
                            var deltaType = delta.TryGetProperty("type", out var dt) && dt.ValueKind == JsonValueKind.String ? dt.GetString() : null;
                            if (deltaType == "thinking_delta")
                            {
                                if (delta.TryGetProperty("thinking", out var thinking) && thinking.ValueKind == JsonValueKind.String)
                                    result.Reasoning = thinking.GetString();
                            }
                            else if (delta.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                            {
                                result.Content = text.GetString();
                            }
                            return result;
                        }
                        if (evtType == "content_block_start"
                            && root.TryGetProperty("content_block", out var block)
                            && block.TryGetProperty("type", out var blockType) && blockType.ValueKind == JsonValueKind.String
                            && blockType.GetString() == "thinking"
                            && block.TryGetProperty("thinking", out var startThinking) && startThinking.ValueKind == JsonValueKind.String)
                        {
                            result.Reasoning = startThinking.GetString();
                            return result;
                        }
                    }
                    if (root.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                    {
                        var contentSb = new StringBuilder();
                        var reasoningSb = new StringBuilder();
                        foreach (var item in content.EnumerateArray())
                        {
                            var itemType = item.TryGetProperty("type", out var it) && it.ValueKind == JsonValueKind.String ? it.GetString() : null;
                            if (itemType == "thinking" && item.TryGetProperty("thinking", out var t) && t.ValueKind == JsonValueKind.String)
                                reasoningSb.Append(t.GetString());
                            else if (item.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                                contentSb.Append(text.GetString());
                        }
                        result.Content = contentSb.ToString();
                        result.Reasoning = reasoningSb.ToString();
                    }
                    return result;
                }

                default:
                    return result;
            }
        }

        private static DeltaResult ExtractNonStream(string rawJson, ProtocolType protocol)
        {
            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                var result = new DeltaResult();
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    var contentSb = new StringBuilder();
                    var reasoningSb = new StringBuilder();
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var piece = ExtractDelta(item, protocol);
                        if (!string.IsNullOrEmpty(piece.Content)) contentSb.Append(piece.Content);
                        if (!string.IsNullOrEmpty(piece.Reasoning)) reasoningSb.Append(piece.Reasoning);
                    }
                    result.Content = contentSb.ToString();
                    result.Reasoning = reasoningSb.ToString();
                    return result;
                }
                var single = ExtractDelta(doc.RootElement, protocol);
                if (string.IsNullOrEmpty(single.Content) && string.IsNullOrEmpty(single.Reasoning))
                {
                    // Unknown JSON shape: fall back to raw text as content.
                    single.Content = rawJson;
                }
                return single;
            }
            catch
            {
                return new DeltaResult { Content = rawJson };
            }
        }

        private static string ExtractErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body)) return Loc.T("请求失败，无响应内容", "Request failed with empty response");
            try
            {
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out var err))
                {
                    if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                        return msg.GetString();
                    if (err.ValueKind == JsonValueKind.String)
                        return err.GetString();
                }
                if (doc.RootElement.TryGetProperty("message", out var topMsg))
                    return topMsg.GetString();
            }
            catch
            {
                // Return raw truncated body if not JSON.
            }
            return body.Length > 240 ? body.Substring(0, 240) + "..." : body;
        }
    }
}
