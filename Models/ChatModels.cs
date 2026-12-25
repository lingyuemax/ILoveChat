using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using LiteAIChat.Services;

namespace LiteAIChat.Models
{
    public enum ProtocolType
    {
        OpenAI,
        Gemini,
        Claude
    }

    public class ApiPreset
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Name { get; set; } = Loc.T("自定义预设", "Custom Preset");
        public ProtocolType Protocol { get; set; } = ProtocolType.OpenAI;
        public string BaseUrl { get; set; } = "";
        public string CustomAppendPath { get; set; } = "";
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "";
        public bool? EnableSystemPrompt { get; set; }
        public string SystemPrompt { get; set; }
        public bool IsBuiltIn { get; set; }
    }

    public class AppSettings
    {
        public string ApiKey { get; set; } = "";
        public string BaseUrl { get; set; } = "";
        public ProtocolType Protocol { get; set; } = ProtocolType.OpenAI;
        public string CustomAppendPath { get; set; } = "";
        public string Model { get; set; } = "";
        public string SystemPrompt { get; set; } = Loc.T("你是一个简洁、准确、友好的AI助手。", "You are a concise, accurate, and friendly AI assistant.");
        public bool EnableSystemPrompt { get; set; } = true;
        public const string DefaultThemeId = "light";
        public string ThemeId { get; set; } = DefaultThemeId;
        public double UiZoom { get; set; } = 1.0;
        public bool EnableThinking { get; set; }
        public bool IsSidebarOpen { get; set; } = true;
        public string ChatStorageDirectory { get; set; } = "";
        public string ActivePresetId { get; set; } = "default-relay";
        public List<ApiPreset> Presets { get; set; } = new List<ApiPreset>();
    }

    public class ChatAttachment
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string FileName { get; set; } = "";
        public string MimeType { get; set; } = "";
        public bool IsImage { get; set; }
        public string StoredFileName { get; set; } = "";
        public string Base64Data { get; set; } = "";
        public string TextContent { get; set; } = "";
        public long SizeBytes { get; set; }

        [JsonIgnore]
        public string DisplayBadge => IsImage ? $"{Loc.T("[图片]", "[Image]")} {FileName}" : $"{Loc.T("[文件]", "[File]")} {FileName}";
    }

    public class ChatMessage : INotifyPropertyChanged
    {
        private string _content = "";
        private string _reasoning = "";
        private bool _isError;
        private bool _isStreaming;
        private bool _isReasoningExpanded;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Role { get; set; } = "user"; // "user" | "assistant"

        public string Content
        {
            get => _content;
            set
            {
                if (_content != value)
                {
                    _content = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StreamingText));
                }
            }
        }

        public string Reasoning
        {
            get => _reasoning;
            set
            {
                var next = value ?? "";
                if (_reasoning != next)
                {
                    _reasoning = next;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(HasReasoning));
                    OnPropertyChanged(nameof(StreamingText));
                }
            }
        }

        public bool IsError
        {
            get => _isError;
            set
            {
                if (_isError != value)
                {
                    _isError = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsStreaming
        {
            get => _isStreaming;
            set
            {
                if (_isStreaming != value)
                {
                    _isStreaming = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(StreamingText));
                }
            }
        }

        public bool ThinkingEnabled { get; set; }

        /// <summary>UI-only expand state for the reasoning block.</summary>
        [JsonIgnore]
        public bool IsReasoningExpanded
        {
            get => _isReasoningExpanded;
            set
            {
                if (_isReasoningExpanded != value)
                {
                    _isReasoningExpanded = value;
                    OnPropertyChanged();
                }
            }
        }

        [JsonIgnore]
        public bool HasReasoning => !string.IsNullOrWhiteSpace(Reasoning);

        [JsonIgnore]
        public string StreamingText => IsStreaming && string.IsNullOrEmpty(Content) && HasReasoning
            ? Loc.T("正在深度思考…", "Thinking...")
            : Loc.T("正在生成…", "Generating...");

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public List<ChatAttachment> Attachments { get; set; } = new List<ChatAttachment>();

        [JsonIgnore]
        public bool HasAttachments => Attachments != null && Attachments.Count > 0;

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class ChatSession : INotifyPropertyChanged
    {
        private string _title = LiteAIChat.Services.Loc.NewChat;
        private DateTime _updatedAt = DateTime.Now;
        private bool _isGenerating;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        [JsonIgnore]
        public bool IsGenerating
        {
            get => _isGenerating;
            set
            {
                if (_isGenerating != value)
                {
                    _isGenerating = value;
                    OnPropertyChanged();
                }
            }
        }

        public string Title
        {
            get => _title;
            set
            {
                var normalized = NormalizeTitle(value);
                if (_title != normalized)
                {
                    _title = normalized;
                    OnPropertyChanged();
                }
            }
        }

        public static string NormalizeTitle(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return LiteAIChat.Services.Loc.NewChat;
            var sb = new System.Text.StringBuilder(raw.Length);
            bool prevSpace = false;
            foreach (var ch in raw)
            {
                if (char.IsWhiteSpace(ch))
                {
                    if (!prevSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    prevSpace = false;
                }
            }
            if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                sb.Length--;
            return sb.Length > 0 ? sb.ToString() : LiteAIChat.Services.Loc.NewChat;
        }

        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public List<ChatAttachment> Attachments { get; set; } = new List<ChatAttachment>();

        [JsonIgnore]
        public bool HasAttachments => Attachments != null && Attachments.Count > 0;

        public DateTime UpdatedAt
        {
            get => _updatedAt;
            set
            {
                if (_updatedAt != value)
                {
                    _updatedAt = value;
                    OnPropertyChanged();
                }
            }
        }

        public ObservableCollection<ChatMessage> Messages { get; set; } = new ObservableCollection<ChatMessage>();

        [JsonIgnore]
        public bool IsLoaded { get; set; } = true;

        [JsonIgnore]
        public string RelativePath { get; set; } = "";

        public event PropertyChangedEventHandler PropertyChanged;
        protected void OnPropertyChanged([CallerMemberName] string name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class ChatSessionSummary
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = LiteAIChat.Services.Loc.NewChat;
        public DateTime CreatedAt { get; set; } = DateTime.Now;
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
        public string RelativePath { get; set; } = "";
        public List<string> AttachmentFiles { get; set; } = new List<string>();
    }

    public class ChatSessionIndex
    {
        public int Version { get; set; } = 1;
        public List<ChatSessionSummary> Sessions { get; set; } = new List<ChatSessionSummary>();
    }

    public class ThemeDefinition
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsDark { get; set; }
        public string Sky { get; set; } = "";
        public int Radius { get; set; } = 12;
        public string HeadlineFont { get; set; } = "Microsoft YaHei UI, Segoe UI";
        public string BgPrimary { get; set; }
        public string BgSecondary { get; set; }
        public string BgInput { get; set; }
        public string BgSurface { get; set; }
        public string BgCard { get; set; }
        public string BgHover { get; set; }
        public string BgCodeBlock { get; set; }
        public string BgUserBubble { get; set; }
        public string BgAssistantBubble { get; set; }
        public string Border { get; set; }
        public string BorderSubtle { get; set; }
        public string TextPrimary { get; set; }
        public string TextSecondary { get; set; }
        public string TextTertiary { get; set; }
        public string Caption { get; set; }
        public string TextOnAccent { get; set; }
        public string Accent { get; set; }
        public string AccentHover { get; set; }
        public string BrandText { get; set; }
        public string AccentSoft { get; set; }
        public string SidebarActive { get; set; }
        public string SidebarActiveText { get; set; }
        public string SidebarHover { get; set; }
        public string ErrorBg { get; set; }
        public string ErrorText { get; set; }
    }
}
