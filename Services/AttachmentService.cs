using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LiteAIChat.Models;

namespace LiteAIChat.Services
{
    public static class AttachmentService
    {
        private const long MaxImageBytes = 10 * 1024 * 1024;
        private const long MaxTextBytes = 1024 * 1024;

        private static readonly Dictionary<string, string> ImageMimeTypes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [".png"] = "image/png",
                [".jpg"] = "image/jpeg",
                [".jpeg"] = "image/jpeg",
                [".webp"] = "image/webp",
                [".gif"] = "image/gif"
            };

        private static readonly HashSet<string> UnsupportedBinaryExtensions =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx",
                ".zip", ".rar", ".7z", ".tar", ".gz", ".exe", ".dll", ".pdb",
                ".bin", ".dat", ".mp3", ".wav", ".mp4", ".avi", ".mov", ".mkv"
            };

        public static string FileDialogFilter =>
            Loc.T("图片与文本文件", "Images & Text Files") + "|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.txt;*.md;*.json;*.xml;*.yaml;*.yml;*.csv;*.tsv;*.log;*.ini;*.conf;*.toml;*.html;*.htm;*.css;*.js;*.ts;*.py;*.cs;*.java;*.c;*.cpp;*.h;*.go;*.rs;*.sh;*.ps1;*.bat;*.sql" +
            "|" + Loc.T("图片文件", "Image Files") + " (*.png;*.jpg;*.jpeg;*.webp;*.gif)|*.png;*.jpg;*.jpeg;*.webp;*.gif" +
            "|" + Loc.T("文本与代码文件", "Text & Code Files") + "|*.txt;*.md;*.json;*.xml;*.yaml;*.yml;*.csv;*.log;*.py;*.cs;*.js;*.ts;*.html;*.css;*.sql" +
            "|" + Loc.T("所有文件", "All Files") + "|*.*";

        public static bool TryLoad(string filePath, out ChatAttachment attachment, out string error)
        {
            attachment = null;
            error = null;

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                error = Loc.T("文件不存在", "File does not exist");
                return false;
            }

            var info = new FileInfo(filePath);
            var ext = info.Extension ?? "";

            if (ImageMimeTypes.TryGetValue(ext, out var mime))
            {
                if (info.Length == 0)
                {
                    error = Loc.T($"{info.Name}：图片文件为空", $"{info.Name}: Image file is empty");
                    return false;
                }
                if (info.Length > MaxImageBytes)
                {
                    error = Loc.T($"{info.Name}：图片超过 10 MB 上限", $"{info.Name}: Image exceeds the 10 MB limit");
                    return false;
                }

                var bytes = File.ReadAllBytes(filePath);
                attachment = new ChatAttachment
                {
                    FileName = info.Name,
                    MimeType = mime,
                    IsImage = true,
                    Base64Data = Convert.ToBase64String(bytes),
                    SizeBytes = info.Length
                };
                return true;
            }

            if (UnsupportedBinaryExtensions.Contains(ext))
            {
                error = Loc.T($"{info.Name}：暂不支持该二进制文档，仅支持图片与纯文本/代码文件", $"{info.Name}: Binary documents are not supported; only images and plain text/code files are allowed");
                return false;
            }

            if (info.Length > MaxTextBytes)
            {
                error = Loc.T($"{info.Name}：文本文件超过 1 MB 上限", $"{info.Name}: Text file exceeds the 1 MB limit");
                return false;
            }

            var rawBytes = File.ReadAllBytes(filePath);
            if (LooksLikeBinary(rawBytes))
            {
                error = Loc.T($"{info.Name}：检测到非纯文本内容，仅支持图片与纯文本/代码文件", $"{info.Name}: Non-text content detected; only images and plain text/code files are allowed");
                return false;
            }

            var text = DecodeText(rawBytes);
            attachment = new ChatAttachment
            {
                FileName = info.Name,
                MimeType = "text/plain",
                IsImage = false,
                TextContent = text,
                SizeBytes = info.Length
            };
            return true;
        }

        private static bool LooksLikeBinary(byte[] bytes)
        {
            var checkLen = Math.Min(bytes.Length, 4096);
            for (int i = 0; i < checkLen; i++)
            {
                if (bytes[i] == 0) return true;
            }
            return false;
        }

        private static string DecodeText(byte[] bytes)
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
            }
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
