using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using LiteAIChat.Models;

namespace LiteAIChat.Services
{
    public class StorageService
    {
        private const string IndexFileName = "sessions.index.json";
        private const string LegacySessionsFileName = "sessions.json";
        private const string SessionsFolderName = "sessions";
        private const string AttachmentsFolderName = "attachments";

        private readonly string _dataDir;
        private readonly string _settingsPath;
        private readonly JsonSerializerOptions _jsonOptions;
        private readonly JsonSerializerOptions _sessionWriteOptions;

        // Cross-process write lock so several app windows/instances can save concurrently.
        private static readonly Mutex StorageMutex = new Mutex(false, @"Local\LiteAIChat_Storage_Lock");

        public StorageService()
        {
            _dataDir = ResolveDataDirectory();
            Directory.CreateDirectory(_dataDir);
            _settingsPath = Path.Combine(_dataDir, "settings.json");

            _jsonOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter() }
            };

            _sessionWriteOptions = new JsonSerializerOptions
            {
                WriteIndented = true,
                IgnoreNullValues = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                Converters = { new JsonStringEnumConverter() }
            };
        }

        public string DefaultDataDirectory => _dataDir;

        public string ResolveSessionsDirectory(string customDir)
            => string.IsNullOrWhiteSpace(customDir) ? _dataDir : customDir.Trim();

        public string GetIndexFilePath(string customDir)
            => Path.Combine(ResolveSessionsDirectory(customDir), IndexFileName);

        public string GetSessionsRootDirectory(string customDir)
            => Path.Combine(ResolveSessionsDirectory(customDir), SessionsFolderName);

        public string GetAttachmentsDirectory(string customDir)
            => Path.Combine(ResolveSessionsDirectory(customDir), AttachmentsFolderName);

        public string GetLegacySessionsFilePath(string customDir)
            => Path.Combine(ResolveSessionsDirectory(customDir), LegacySessionsFileName);

        public bool HasChatData(string customDir)
        {
            if (File.Exists(GetIndexFilePath(customDir)) || File.Exists(GetLegacySessionsFilePath(customDir)))
                return true;

            var sessionsRoot = GetSessionsRootDirectory(customDir);
            return Directory.Exists(sessionsRoot)
                && Directory.EnumerateFiles(sessionsRoot, "*.json", SearchOption.AllDirectories).Any();
        }

        public void EnsureDirectoryWritable(string dir)
        {
            var resolved = ResolveSessionsDirectory(dir);
            Directory.CreateDirectory(resolved);
            var probe = Path.Combine(resolved, ".write_test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }

        private static string ResolveDataDirectory()
        {
            var exePath = Process.GetCurrentProcess().MainModule?.FileName;
            var exeName = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : "";
            var exeDir = (!string.IsNullOrEmpty(exePath) && !string.Equals(exeName, "dotnet", StringComparison.OrdinalIgnoreCase))
                ? Path.GetDirectoryName(exePath)
                : AppDomain.CurrentDomain.BaseDirectory;
            var localDir = Path.Combine(exeDir, "data");
            try
            {
                Directory.CreateDirectory(localDir);
                var probe = Path.Combine(localDir, ".write_test");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return localDir;
            }
            catch
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    Loc.AppName,
                    "data");
            }
        }

        public AppSettings LoadSettings()
        {
            try
            {
                if (File.Exists(_settingsPath))
                {
                    var json = ReadAllTextShared(_settingsPath);
                    var loaded = JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions);
                    if (loaded != null) return loaded;
                }
            }
            catch
            {
                // Fallback to defaults if file is corrupted.
            }
            return new AppSettings();
        }

        public void SaveSettings(AppSettings settings)
        {
            WithStorageLock(() => WriteAtomic(_settingsPath, JsonSerializer.Serialize(settings, _jsonOptions)));
        }

        private static void WithStorageLock(Action action)
        {
            bool owned = false;
            try
            {
                try { owned = StorageMutex.WaitOne(TimeSpan.FromSeconds(10)); }
                catch (AbandonedMutexException) { owned = true; }
                action();
            }
            finally
            {
                if (owned)
                {
                    try { StorageMutex.ReleaseMutex(); } catch { }
                }
            }
        }

        private static string ReadAllTextShared(string path)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                try
                {
                    using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var sr = new StreamReader(fs, Encoding.UTF8, true))
                        return sr.ReadToEnd();
                }
                catch (IOException)
                {
                    Thread.Sleep(40);
                }
            }
            return File.ReadAllText(path, Encoding.UTF8);
        }

        /// <summary>
        /// Loads lightweight session summaries (without message bodies) and migrates legacy single-file storage if needed.
        /// </summary>
        public List<ChatSession> LoadSessionSummaries(string customDir = null)
        {
            var dir = ResolveSessionsDirectory(customDir);
            var indexPath = GetIndexFilePath(dir);
            var legacyPath = GetLegacySessionsFilePath(dir);

            if (!File.Exists(indexPath) && File.Exists(legacyPath))
            {
                MigrateLegacySessionsFile(dir, legacyPath);
            }

            var index = ReadIndexOrRebuild(dir);
            return index.Sessions
                .OrderByDescending(s => s.UpdatedAt)
                .Select(s => new ChatSession
                {
                    Id = string.IsNullOrWhiteSpace(s.Id) ? Guid.NewGuid().ToString("N") : s.Id,
                    Title = string.IsNullOrWhiteSpace(s.Title) ? Loc.NewChat : s.Title,
                    CreatedAt = s.CreatedAt == default ? DateTime.Now : s.CreatedAt,
                    UpdatedAt = s.UpdatedAt == default ? DateTime.Now : s.UpdatedAt,
                    RelativePath = s.RelativePath ?? "",
                    IsLoaded = false
                })
                .ToList();
        }

        /// <summary>
        /// Lazily loads messages and hydrates attachments for a single session.
        /// </summary>
        public void EnsureSessionLoaded(ChatSession session, string customDir = null)
        {
            if (session == null || session.IsLoaded) return;

            var dir = ResolveSessionsDirectory(customDir);
            var filePath = ResolveSessionFilePath(dir, session);
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                try
                {
                    var json = ReadAllTextShared(filePath);
                    var diskSession = JsonSerializer.Deserialize<ChatSession>(json, _jsonOptions);
                    if (diskSession != null)
                    {
                        var attachmentsDir = GetAttachmentsDirectory(dir);
                        session.Messages.Clear();
                        if (diskSession.Messages != null)
                        {
                            foreach (var msg in diskSession.Messages)
                            {
                                msg.IsStreaming = false;
                                HydrateMessageAttachments(msg, attachmentsDir);
                                session.Messages.Add(msg);
                            }
                        }

                        if (!string.IsNullOrWhiteSpace(diskSession.Title))
                            session.Title = diskSession.Title;
                        if (diskSession.CreatedAt != default)
                            session.CreatedAt = diskSession.CreatedAt;
                        if (diskSession.UpdatedAt != default)
                            session.UpdatedAt = diskSession.UpdatedAt;
                    }
                }
                catch
                {
                    // Keep empty message list if individual session file is corrupted.
                }
            }

            session.IsLoaded = true;
        }

        /// <summary>
        /// Releases in-memory messages and attachment payloads when switching away from a session.
        /// </summary>
        public void UnloadSessionMessages(ChatSession session)
        {
            if (session == null || !session.IsLoaded) return;
            session.Messages.Clear();
            session.IsLoaded = false;
        }

        /// <summary>
        /// Saves a single session to its time-partitioned file, externalizes attachments, and updates the summary index.
        /// </summary>
        public void SaveSession(ChatSession session, string customDir = null)
        {
            if (session == null) return;
            WithStorageLock(() => SaveSessionCore(session, customDir));
        }

        private void SaveSessionCore(ChatSession session, string customDir)
        {
            var dir = ResolveSessionsDirectory(customDir);
            Directory.CreateDirectory(dir);

            var index = ReadIndexOrRebuild(dir);
            if (!session.IsLoaded)
            {
                UpsertSummary(index, session, null);
                WriteIndex(dir, index);
                return;
            }

            if (string.IsNullOrWhiteSpace(session.Id))
                session.Id = Guid.NewGuid().ToString("N");
            if (session.CreatedAt == default)
                session.CreatedAt = DateTime.Now;

            var attachmentFiles = ExternalizeSessionAttachments(session, dir);
            var sessionPath = ResolveOrAssignSessionFilePath(dir, session);
            Directory.CreateDirectory(Path.GetDirectoryName(sessionPath));

            var stripped = BuildStorageCopy(session);
            WriteAtomic(sessionPath, JsonSerializer.Serialize(stripped, _sessionWriteOptions));

            UpsertSummary(index, session, attachmentFiles);
            WriteIndex(dir, index);
        }

        /// <summary>
        /// Deletes a session file, updates the summary index, and garbage-collects unreferenced attachment files.
        /// </summary>
        public void DeleteSession(ChatSession session, string customDir = null)
        {
            if (session == null) return;
            WithStorageLock(() => DeleteSessionCore(session, customDir));
        }

        private void DeleteSessionCore(ChatSession session, string customDir)
        {
            var dir = ResolveSessionsDirectory(customDir);
            var index = ReadIndexOrRebuild(dir);
            var existingSummary = index.Sessions.FirstOrDefault(s => s.Id == session.Id);

            var candidateAttachments = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (existingSummary?.AttachmentFiles != null)
            {
                foreach (var file in existingSummary.AttachmentFiles)
                    if (!string.IsNullOrWhiteSpace(file)) candidateAttachments.Add(file);
            }
            foreach (var file in CollectAttachmentFileNames(session))
            {
                candidateAttachments.Add(file);
            }

            if (existingSummary != null)
            {
                index.Sessions.Remove(existingSummary);
                WriteIndex(dir, index);
            }

            var sessionPath = ResolveSessionFilePath(dir, session, existingSummary?.RelativePath);
            if (!string.IsNullOrEmpty(sessionPath) && File.Exists(sessionPath))
            {
                File.Delete(sessionPath);
                TryDeleteEmptyMonthFolder(Path.GetDirectoryName(sessionPath), GetSessionsRootDirectory(dir));
            }

            CleanupUnreferencedAttachments(dir, index, candidateAttachments);
        }

        private void MigrateLegacySessionsFile(string dir, string legacyPath)
        {
            try
            {
                var json = ReadAllTextShared(legacyPath);
                var legacySessions = JsonSerializer.Deserialize<List<ChatSession>>(json, _jsonOptions);
                if (legacySessions == null) return;

                var index = new ChatSessionIndex();
                foreach (var session in legacySessions)
                {
                    if (session == null) continue;
                    if (string.IsNullOrWhiteSpace(session.Id))
                        session.Id = Guid.NewGuid().ToString("N");
                    if (session.CreatedAt == default)
                        session.CreatedAt = session.UpdatedAt != default ? session.UpdatedAt : DateTime.Now;
                    if (session.UpdatedAt == default)
                        session.UpdatedAt = session.CreatedAt;

                    session.IsLoaded = true;
                    if (session.Messages != null)
                    {
                        foreach (var msg in session.Messages)
                            msg.IsStreaming = false;
                    }

                    var attachmentFiles = ExternalizeSessionAttachments(session, dir);
                    var sessionPath = ResolveOrAssignSessionFilePath(dir, session);
                    Directory.CreateDirectory(Path.GetDirectoryName(sessionPath));
                    WriteAtomic(sessionPath, JsonSerializer.Serialize(BuildStorageCopy(session), _sessionWriteOptions));

                    UpsertSummary(index, session, attachmentFiles);
                }

                WriteIndex(dir, index);

                var backupPath = legacyPath + ".bak";
                if (File.Exists(backupPath))
                    backupPath = $"{legacyPath}.{DateTime.Now:yyyyMMddHHmmss}.bak";
                File.Move(legacyPath, backupPath);
            }
            catch
            {
                // Leave legacy file untouched if migration fails so no history is lost.
            }
        }

        private ChatSessionIndex ReadIndexOrRebuild(string dir)
        {
            var indexPath = GetIndexFilePath(dir);
            if (File.Exists(indexPath))
            {
                try
                {
                    var json = ReadAllTextShared(indexPath);
                    var loaded = JsonSerializer.Deserialize<ChatSessionIndex>(json, _jsonOptions);
                    if (loaded?.Sessions != null)
                        return loaded;
                }
                catch
                {
                    // Rebuild below if index is corrupted.
                }
            }

            var rebuilt = RebuildIndexFromDisk(dir);
            if (rebuilt.Sessions.Count > 0)
            {
                Directory.CreateDirectory(dir);
                WriteIndex(dir, rebuilt);
            }
            return rebuilt;
        }

        private ChatSessionIndex RebuildIndexFromDisk(string dir)
        {
            var index = new ChatSessionIndex();
            var sessionsRoot = GetSessionsRootDirectory(dir);
            if (!Directory.Exists(sessionsRoot)) return index;

            foreach (var file in Directory.EnumerateFiles(sessionsRoot, "*.json", SearchOption.AllDirectories))
            {
                try
                {
                    var json = ReadAllTextShared(file);
                    var session = JsonSerializer.Deserialize<ChatSession>(json, _jsonOptions);
                    if (session == null) continue;

                    if (string.IsNullOrWhiteSpace(session.Id))
                        session.Id = Path.GetFileNameWithoutExtension(file);
                    session.RelativePath = GetRelativePath(dir, file);

                    var attachmentFiles = CollectAttachmentFileNames(session);
                    UpsertSummary(index, session, attachmentFiles);
                }
                catch
                {
                    // Skip unreadable session files during index rebuild.
                }
            }

            index.Sessions = index.Sessions.OrderByDescending(s => s.UpdatedAt).ToList();
            return index;
        }

        private void WriteIndex(string dir, ChatSessionIndex index)
        {
            index.Sessions = index.Sessions
                .OrderByDescending(s => s.UpdatedAt)
                .ToList();
            WriteAtomic(GetIndexFilePath(dir), JsonSerializer.Serialize(index, _jsonOptions));
        }

        private static void UpsertSummary(ChatSessionIndex index, ChatSession session, List<string> attachmentFiles)
        {
            var existing = index.Sessions.FirstOrDefault(s => s.Id == session.Id);
            if (existing == null)
            {
                existing = new ChatSessionSummary { Id = session.Id };
                index.Sessions.Add(existing);
            }

            existing.Title = string.IsNullOrWhiteSpace(session.Title) ? Loc.NewChat : session.Title;
            existing.CreatedAt = session.CreatedAt;
            existing.UpdatedAt = session.UpdatedAt;
            if (!string.IsNullOrWhiteSpace(session.RelativePath))
                existing.RelativePath = session.RelativePath.Replace('\\', '/');
            if (attachmentFiles != null)
                existing.AttachmentFiles = attachmentFiles;
        }

        private List<string> ExternalizeSessionAttachments(ChatSession session, string dir)
        {
            var storedFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var attachmentsDir = GetAttachmentsDirectory(dir);

            if (session.Messages == null) return storedFiles.ToList();

            foreach (var msg in session.Messages)
            {
                if (msg.Attachments == null) continue;
                foreach (var att in msg.Attachments)
                {
                    if (att == null) continue;
                    EnsureAttachmentStored(att, attachmentsDir);
                    if (!string.IsNullOrWhiteSpace(att.StoredFileName))
                        storedFiles.Add(att.StoredFileName);
                }
            }

            return storedFiles.ToList();
        }

        private static void EnsureAttachmentStored(ChatAttachment att, string attachmentsDir)
        {
            if (string.IsNullOrWhiteSpace(att.Id))
                att.Id = Guid.NewGuid().ToString("N");

            if (string.IsNullOrWhiteSpace(att.StoredFileName))
            {
                var ext = ResolveAttachmentExtension(att);
                att.StoredFileName = $"{SanitizeFilePart(att.Id)}{ext}";
            }

            var targetPath = SafeCombineInside(attachmentsDir, att.StoredFileName);
            if (string.IsNullOrEmpty(targetPath) || File.Exists(targetPath))
                return;

            if (att.IsImage && !string.IsNullOrEmpty(att.Base64Data))
            {
                Directory.CreateDirectory(attachmentsDir);
                var bytes = Convert.FromBase64String(att.Base64Data);
                File.WriteAllBytes(targetPath, bytes);
            }
            else if (!att.IsImage && att.TextContent != null)
            {
                Directory.CreateDirectory(attachmentsDir);
                File.WriteAllText(targetPath, att.TextContent, new UTF8Encoding(false));
            }
        }

        private static void HydrateMessageAttachments(ChatMessage msg, string attachmentsDir)
        {
            if (msg?.Attachments == null) return;

            foreach (var att in msg.Attachments)
            {
                if (att == null || string.IsNullOrWhiteSpace(att.StoredFileName))
                    continue;

                var filePath = SafeCombineInside(attachmentsDir, att.StoredFileName);
                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                    continue;

                try
                {
                    if (att.IsImage && string.IsNullOrEmpty(att.Base64Data))
                    {
                        att.Base64Data = Convert.ToBase64String(File.ReadAllBytes(filePath));
                    }
                    else if (!att.IsImage && string.IsNullOrEmpty(att.TextContent))
                    {
                        att.TextContent = ReadAllTextShared(filePath);
                    }
                }
                catch
                {
                    // Keep metadata intact even if attachment file is unreadable.
                }
            }
        }

        private static ChatSession BuildStorageCopy(ChatSession session)
        {
            var copy = new ChatSession
            {
                Id = session.Id,
                Title = session.Title,
                CreatedAt = session.CreatedAt,
                UpdatedAt = session.UpdatedAt,
                Messages = new ObservableCollection<ChatMessage>()
            };

            if (session.Messages == null) return copy;

            foreach (var msg in session.Messages)
            {
                var msgCopy = new ChatMessage
                {
                    Id = msg.Id,
                    Role = msg.Role,
                    Content = msg.Content,
                    Reasoning = msg.Reasoning,
                    ThinkingEnabled = msg.ThinkingEnabled,
                    IsError = msg.IsError,
                    IsStreaming = false,
                    CreatedAt = msg.CreatedAt,
                    Attachments = new List<ChatAttachment>()
                };

                if (msg.Attachments != null)
                {
                    foreach (var att in msg.Attachments)
                    {
                        if (att == null) continue;
                        var hasExternalFile = !string.IsNullOrWhiteSpace(att.StoredFileName);
                        msgCopy.Attachments.Add(new ChatAttachment
                        {
                            Id = att.Id,
                            FileName = att.FileName,
                            MimeType = att.MimeType,
                            IsImage = att.IsImage,
                            StoredFileName = att.StoredFileName,
                            SizeBytes = att.SizeBytes,
                            Base64Data = hasExternalFile ? null : att.Base64Data,
                            TextContent = hasExternalFile ? null : att.TextContent
                        });
                    }
                }

                copy.Messages.Add(msgCopy);
            }

            return copy;
        }

        private static List<string> CollectAttachmentFileNames(ChatSession session)
        {
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (session?.Messages == null) return files.ToList();

            foreach (var msg in session.Messages)
            {
                if (msg.Attachments == null) continue;
                foreach (var att in msg.Attachments)
                {
                    if (!string.IsNullOrWhiteSpace(att?.StoredFileName))
                        files.Add(att.StoredFileName);
                }
            }
            return files.ToList();
        }

        private void CleanupUnreferencedAttachments(string dir, ChatSessionIndex index, HashSet<string> candidates)
        {
            if (candidates.Count == 0) return;

            var stillUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var summary in index.Sessions)
            {
                if (summary.AttachmentFiles == null) continue;
                foreach (var file in summary.AttachmentFiles)
                    stillUsed.Add(file);
            }

            var attachmentsDir = GetAttachmentsDirectory(dir);
            foreach (var file in candidates)
            {
                if (stillUsed.Contains(file)) continue;
                var fullPath = SafeCombineInside(attachmentsDir, file);
                if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
                {
                    try { File.Delete(fullPath); } catch { }
                }
            }
        }

        private static string ResolveAttachmentExtension(ChatAttachment att)
        {
            var ext = Path.GetExtension(att.FileName ?? "");
            if (!string.IsNullOrWhiteSpace(ext) && ext.Length <= 12 && ext.IndexOfAny(Path.GetInvalidFileNameChars()) < 0)
                return ext.ToLowerInvariant();

            if (att.IsImage)
            {
                return att.MimeType?.ToLowerInvariant() switch
                {
                    "image/jpeg" => ".jpg",
                    "image/webp" => ".webp",
                    "image/gif" => ".gif",
                    _ => ".png"
                };
            }

            return ".txt";
        }

        private static string ResolveOrAssignSessionFilePath(string dir, ChatSession session)
        {
            if (string.IsNullOrWhiteSpace(session.RelativePath))
            {
                var monthFolder = session.CreatedAt.ToString("yyyy-MM");
                session.RelativePath = $"{SessionsFolderName}/{monthFolder}/{SanitizeFilePart(session.Id)}.json";
            }

            return SafeCombineInside(dir, session.RelativePath.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string ResolveSessionFilePath(string dir, ChatSession session, string fallbackRelative = null)
        {
            var rel = !string.IsNullOrWhiteSpace(session.RelativePath) ? session.RelativePath : fallbackRelative;
            if (string.IsNullOrWhiteSpace(rel))
            {
                var monthFolder = (session.CreatedAt == default ? DateTime.Now : session.CreatedAt).ToString("yyyy-MM");
                rel = $"{SessionsFolderName}/{monthFolder}/{SanitizeFilePart(session.Id)}.json";
            }

            return SafeCombineInside(dir, rel.Replace('/', Path.DirectorySeparatorChar));
        }

        private static string SafeCombineInside(string baseDir, string relativePath)
        {
            if (string.IsNullOrWhiteSpace(baseDir) || string.IsNullOrWhiteSpace(relativePath))
                return null;

            var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var combined = Path.GetFullPath(Path.Combine(baseDir, relativePath));
            return combined.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase) ? combined : null;
        }

        private static string GetRelativePath(string baseDir, string targetPath)
        {
            var fullBase = Path.GetFullPath(baseDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var fullTarget = Path.GetFullPath(targetPath);
            if (fullTarget.StartsWith(fullBase, StringComparison.OrdinalIgnoreCase))
            {
                return fullTarget.Substring(fullBase.Length).Replace('\\', '/');
            }
            return targetPath.Replace('\\', '/');
        }

        private static string SanitizeFilePart(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return Guid.NewGuid().ToString("N");
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(raw.Length);
            foreach (var ch in raw)
            {
                if (Array.IndexOf(invalid, ch) < 0 && ch != '/' && ch != '\\')
                    sb.Append(ch);
            }
            return sb.Length > 0 ? sb.ToString() : Guid.NewGuid().ToString("N");
        }

        private static void TryDeleteEmptyMonthFolder(string monthDir, string sessionsRoot)
        {
            if (string.IsNullOrEmpty(monthDir) || string.IsNullOrEmpty(sessionsRoot))
                return;

            try
            {
                var fullMonth = Path.GetFullPath(monthDir);
                var fullRoot = Path.GetFullPath(sessionsRoot);
                if (!string.Equals(fullMonth, fullRoot, StringComparison.OrdinalIgnoreCase)
                    && Directory.Exists(fullMonth)
                    && !Directory.EnumerateFileSystemEntries(fullMonth).Any())
                {
                    Directory.Delete(fullMonth);
                }
            }
            catch
            {
                // Ignore cleanup failure for non-essential empty directory.
            }
        }

        private static void WriteAtomic(string targetPath, string content)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(tempPath, content, new UTF8Encoding(false));
                    if (File.Exists(targetPath))
                    {
                        try
                        {
                            File.Replace(tempPath, targetPath, null);
                        }
                        catch (IOException)
                        {
                            File.Copy(tempPath, targetPath, true);
                            try { File.Delete(tempPath); } catch { }
                        }
                    }
                    else
                    {
                        File.Move(tempPath, targetPath);
                    }
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    last = ex;
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    Thread.Sleep(60 * (attempt + 1));
                }
            }
            if (last != null) throw last;
        }
    }
}
