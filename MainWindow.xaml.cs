using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using LiteAIChat.Models;
using LiteAIChat.Services;

namespace LiteAIChat
{
    public partial class MainWindow : Window
    {
        private readonly StorageService _storage = new StorageService();
        private readonly LlmClient _llmClient = new LlmClient();
        private readonly ObservableCollection<ChatSession> _sessions = new ObservableCollection<ChatSession>();
        private readonly ObservableCollection<ChatAttachment> _pendingAttachments = new ObservableCollection<ChatAttachment>();
        private readonly ObservableCollection<ApiPreset> _presets = new ObservableCollection<ApiPreset>();

        private static readonly ConcurrentDictionary<string, MainWindow> GeneratingSessionOwners = new ConcurrentDictionary<string, MainWindow>();

        private AppSettings _settings;
        private ChatSession _activeSession;
        private readonly Dictionary<string, CancellationTokenSource> _activeStreams = new Dictionary<string, CancellationTokenSource>();
        private bool _isLoadingUi;
        private bool _isKeyVisible;
        private DispatcherTimer _zoomToastTimer;

        private bool IsSessionSending(ChatSession session) => session != null && _activeStreams.ContainsKey(session.Id);
        private bool IsActiveSessionSending => IsSessionSending(_activeSession);
        private bool HasAnyActiveStreams => _activeStreams.Count > 0;

        private readonly bool _startNewChat;

        // Browser-style zoom steps (DeepSeek's web client scales the whole window).
        private static readonly double[] UiZoomLevels = { 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5 };

        public MainWindow() : this(false)
        {
        }

        public MainWindow(bool startNewChat)
        {
            _startNewChat = startNewChat;
            InitializeComponent();
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            StateChanged += (sender, args) => MaxRestoreBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
            SizeChanged += (sender, args) => UpdateHeaderResponsive();
            Activated += (sender, args) => RefreshSessionsFromDisk();
            InitializeApp();
            Closing += (s, e) =>
            {
                foreach (var cts in _activeStreams.Values.ToList())
                {
                    try { cts.Cancel(); } catch { }
                }
                SaveActiveSession();
                SaveCurrentSettings();
            };
        }

        private void InitializeApp()
        {
            _isLoadingUi = true;
            try
            {
                _settings = _storage.LoadSettings();
                ApplyUiZoom();
                PresetService.EnsureInitialized(_settings);
                var skins = ThemeService.Themes.Select(theme => new
                {
                    theme.Id,
                    theme.Name,
                    Preview = ThemeService.BuildPreviewBrush(theme),
                    AccentBrush = ThemeService.BuildAccentBrush(theme)
                }).ToList();
                SettingsThemes.ItemsSource = skins;
                ApplySelectedTheme();
                PendingAttachmentsControl.ItemsSource = _pendingAttachments;

                RefreshPresetControls();
                ApplySettingsToInputs();
                ApplySidebarState(_settings.IsSidebarOpen);

                var loadedSessions = _storage.LoadSessionSummaries(_settings.ChatStorageDirectory);
                LoadSessionsIntoUi(loadedSessions);
                if (_startNewChat)
                {
                    var fresh = new ChatSession();
                    _sessions.Insert(0, fresh);
                    SessionListBox.SelectedItem = fresh;
                    SetActiveSession(fresh);
                    _storage.SaveSession(fresh, _settings.ChatStorageDirectory);
                }
            }
            finally
            {
                _isLoadingUi = false;
            }

            UpdateTitleStatus();
            UpdateEmptyState();
        }

        private void RefreshSessionsFromDisk()
        {
            if (_isLoadingUi || _settings == null) return;
            try
            {
                var disk = _storage.LoadSessionSummaries(_settings.ChatStorageDirectory);
                var existingIds = new HashSet<string>(_sessions.Select(s => s.Id));
                bool added = false;
                foreach (var d in disk)
                {
                    if (existingIds.Contains(d.Id)) continue;
                    _sessions.Add(d);
                    added = true;
                }
                if (added)
                {
                    var prevLoading = _isLoadingUi;
                    _isLoadingUi = true;
                    try
                    {
                        var ordered = _sessions.OrderByDescending(s => s.UpdatedAt).ToList();
                        for (int i = 0; i < ordered.Count; i++)
                        {
                            int current = _sessions.IndexOf(ordered[i]);
                            if (current != i) _sessions.Move(current, i);
                        }
                        if (_activeSession != null)
                        {
                            SessionListBox.SelectedItem = _activeSession;
                        }
                    }
                    finally
                    {
                        _isLoadingUi = prevLoading;
                    }
                }
                foreach (var session in _sessions)
                {
                    session.IsGenerating = _activeStreams.ContainsKey(session.Id)
                        || GeneratingSessionOwners.ContainsKey(session.Id);
                }
                UpdateComposerState();
            }
            catch { }
        }

        private void ApplySettingsToInputs()
        {
            ProtocolComboBox.SelectedIndex = (int)_settings.Protocol;
            BaseUrlBox.Text = _settings.BaseUrl ?? "";
            AppendPathBox.Text = _settings.CustomAppendPath ?? "";
            ApiKeyPasswordBox.Password = _settings.ApiKey ?? "";
            ApiKeyPlainBox.Text = _settings.ApiKey ?? "";
            ModelBox.Text = _settings.Model ?? "";
            SystemPromptModeComboBox.SelectedIndex = _settings.EnableSystemPrompt ? 0 : 1;
            SystemPromptBox.Text = _settings.SystemPrompt ?? "";
            if (ThinkingToggle != null) ThinkingToggle.IsChecked = _settings.EnableThinking;
            UpdateSystemPromptUiState();
            UpdateChatStorageUi();
            UpdateEndpointPreview();
        }

        private void LoadSessionsIntoUi(List<ChatSession> loadedSessions)
        {
            if (loadedSessions.Count == 0)
            {
                var initial = new ChatSession();
                loadedSessions.Add(initial);
                _storage.SaveSession(initial, _settings.ChatStorageDirectory);
            }

            _sessions.Clear();
            foreach (var session in loadedSessions.OrderByDescending(s => s.UpdatedAt))
            {
                _sessions.Add(session);
            }

            SessionListBox.ItemsSource = _sessions;
            SessionListBox.SelectedIndex = 0;
            SetActiveSession(_sessions[0]);
        }

        private void UpdateChatStorageUi()
        {
            var customDir = _settings.ChatStorageDirectory ?? "";
            var effectiveDir = _storage.ResolveSessionsDirectory(customDir);
            ChatStorageDirBox.Text = string.IsNullOrWhiteSpace(customDir) ? Loc.T("默认位置", "Default location") : customDir;
            ChatStoragePathPreview.Text = Loc.T(
                $"实际保存：{Path.Combine(effectiveDir, "sessions")}（索引：sessions.index.json）",
                $"Saved in: {Path.Combine(effectiveDir, "sessions")} (index: sessions.index.json)");
        }

        private void SetActiveSession(ChatSession session)
        {
            var previous = _activeSession;
            if (previous != null && previous != session)
            {
                _storage.SaveSession(previous, _settings.ChatStorageDirectory);
                if (!IsSessionSending(previous))
                {
                    _storage.UnloadSessionMessages(previous);
                }
            }

            if (session != null)
            {
                _storage.EnsureSessionLoaded(session, _settings.ChatStorageDirectory);
                session.IsGenerating = _activeStreams.ContainsKey(session.Id)
                    || GeneratingSessionOwners.ContainsKey(session.Id);
            }

            _activeSession = session;
            MessagesItemsControl.ItemsSource = _activeSession?.Messages;
            HeaderTitle.Text = _activeSession?.Title ?? Loc.NewChat;
            UpdateComposerState();
            UpdateEmptyState();
            ScrollToBottom();
        }

        private void UpdateEmptyState()
        {
            bool empty = _activeSession == null || _activeSession.Messages.Count == 0;
            EmptyStatePanel.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            ChatScrollViewer.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;

            if (empty)
            {
                int hour = DateTime.Now.Hour;
                var greeting = hour < 5 ? Loc.T("夜深了", "Late night") : hour < 11 ? Loc.T("早上好", "Good morning") :
                    hour < 14 ? Loc.T("中午好", "Good afternoon") : hour < 18 ? Loc.T("下午好", "Good afternoon") : Loc.T("晚上好", "Good evening");
                WelcomeStatusLine.Text = Loc.T($"{greeting}，我是我爱聊天", $"{greeting}, I'm {Loc.AppName}");
            }
        }

        private void UpdateTitleStatus()
        {
            TitleProtocolText.Text = _settings.Protocol.ToString();
            TitleModelText.Text = string.IsNullOrWhiteSpace(_settings.Model) ? Loc.T("未设置模型", "No model set") : _settings.Model.Trim();
            bool hasPrompt = _settings.EnableSystemPrompt && !string.IsNullOrWhiteSpace(_settings.SystemPrompt);
            TitleModelText.ToolTip = hasPrompt ? Loc.T($"系统提示词：{_settings.SystemPrompt}", $"System prompt: {_settings.SystemPrompt}") : Loc.T("未启用系统提示词", "System prompt disabled");
            UpdateEndpointPreview();
            UpdateEmptyState();
        }

        private void UpdateEndpointPreview()
        {
            EndpointPreviewText.Text = Loc.T("实际请求：", "Endpoint: ") + LlmClient.BuildEndpointUrl(_settings);
        }

        private void ApplySidebarState(bool open)
        {
            _settings.IsSidebarOpen = open;
            SidebarColumn.Width = open ? new GridLength(260) : new GridLength(0);
            SidebarPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        }

        private void SaveActiveSession()
        {
            if (_activeSession != null)
            {
                _storage.SaveSession(_activeSession, _settings.ChatStorageDirectory);
            }
        }

        private void PromoteSessionToTop(ChatSession session)
        {
            var idx = _sessions.IndexOf(session);
            if (idx <= 0) return;

            var prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                _sessions.Move(idx, 0);
                if (_activeSession != null)
                {
                    SessionListBox.SelectedItem = _activeSession;
                }
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private bool SaveCurrentSettings(bool showNotice = false, string customNotice = null)
        {
            try
            {
                _storage.SaveSettings(_settings);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                if (SettingsPanel.IsVisible)
                {
                    SettingsSavedNotice.Text = Loc.T("设置未保存，请检查文件夹写入权限", "Settings not saved. Check folder write permissions.");
                    SettingsSavedNotice.Visibility = Visibility.Visible;
                }
                return false;
            }
            if (showNotice)
            {
                SettingsSavedNotice.Text = customNotice ?? Loc.T("配置已保存到本地", "Settings saved locally");
                SettingsSavedNotice.Visibility = Visibility.Visible;
                _ = HideSavedNoticeLaterAsync();
            }
            return true;
        }

        private async Task HideSavedNoticeLaterAsync()
        {
            await Task.Delay(1800);
            Dispatcher.Invoke(() => SettingsSavedNotice.Visibility = Visibility.Collapsed);
        }

        private void AttachFile_Click(object sender, RoutedEventArgs e)
        {
            if (IsActiveSessionSending || IsOwnedByOtherWindow(_activeSession)) return;

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("选择图片或纯文本/代码文件", "Select images or plain text/code files"),
                Filter = AttachmentService.FileDialogFilter,
                Multiselect = true
            };

            if (dialog.ShowDialog(this) != true) return;

            var errors = new List<string>();
            foreach (var path in dialog.FileNames)
            {
                if (AttachmentService.TryLoad(path, out var attachment, out var err))
                {
                    _pendingAttachments.Add(attachment);
                }
                else if (!string.IsNullOrEmpty(err))
                {
                    errors.Add(err);
                }
            }

            if (errors.Count > 0)
            {
                MessageBox.Show(this, string.Join("\n", errors), Loc.T("部分文件未添加", "Some files were skipped"), MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void RemovePendingAttachment_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is ChatAttachment att)
            {
                _pendingAttachments.Remove(att);
            }
        }

        private async void SendMessage_Click(object sender, RoutedEventArgs e)
        {
            await SendCurrentInputAsync();
        }

        private async void InputTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                await SendCurrentInputAsync();
            }
        }

        private async Task SendCurrentInputAsync()
        {
            var text = InputTextBox.Text?.Trim() ?? "";
            if (string.IsNullOrEmpty(text) && _pendingAttachments.Count == 0) return;

            if (_activeSession == null)
            {
                var created = new ChatSession();
                _sessions.Insert(0, created);
                SessionListBox.SelectedItem = created;
                SetActiveSession(created);
            }

            var targetSession = _activeSession;
            if (IsSessionSending(targetSession) || !GeneratingSessionOwners.TryAdd(targetSession.Id, this))
            {
                UpdateComposerState();
                return;
            }

            var cts = new CancellationTokenSource();
            _activeStreams[targetSession.Id] = cts;
            targetSession.IsGenerating = true;
            UpdateComposerState();

            var storageDir = _settings.ChatStorageDirectory;
            _storage.EnsureSessionLoaded(targetSession, storageDir);

            var attachments = _pendingAttachments.ToList();
            InputTextBox.Text = "";
            _pendingAttachments.Clear();

            if (targetSession.Messages.Count == 0)
            {
                var rawTitle = !string.IsNullOrEmpty(text) ? text : attachments[0].FileName;
                var titleSource = ChatSession.NormalizeTitle(rawTitle);
                targetSession.Title = titleSource.Length > 18 ? titleSource.Substring(0, 18) + "..." : titleSource;
                if (targetSession == _activeSession)
                    HeaderTitle.Text = targetSession.Title;
            }

            var userMsg = new ChatMessage
            {
                Role = "user",
                Content = text,
                Attachments = attachments,
                CreatedAt = DateTime.Now
            };
            targetSession.Messages.Add(userMsg);
            targetSession.UpdatedAt = DateTime.Now;
            PromoteSessionToTop(targetSession);

            var historySnapshot = targetSession.Messages.ToList();

            bool enableThinking = ThinkingToggle.IsChecked == true;

            var assistantMsg = new ChatMessage
            {
                Role = "assistant",
                Content = "",
                Reasoning = "",
                IsStreaming = true,
                ThinkingEnabled = enableThinking,
                CreatedAt = DateTime.Now
            };
            targetSession.Messages.Add(assistantMsg);

            if (targetSession == _activeSession)
            {
                UpdateEmptyState();
                ScrollToBottom();
            }
            _storage.SaveSession(targetSession, storageDir);

            try
            {
                await _llmClient.StreamChatAsync(
                    _settings,
                    historySnapshot,
                    enableThinking,
                    delta =>
                    {
                        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                        Dispatcher.Invoke(() =>
                        {
                            assistantMsg.Content += delta;
                            if (targetSession == _activeSession)
                                ScrollToBottom();
                        });
                    },
                    reasoningDelta =>
                    {
                        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
                        Dispatcher.Invoke(() =>
                        {
                            if (!assistantMsg.ThinkingEnabled || string.IsNullOrEmpty(reasoningDelta)) return;
                            assistantMsg.Reasoning += reasoningDelta;
                            if (!assistantMsg.IsReasoningExpanded)
                                assistantMsg.IsReasoningExpanded = true;
                            if (targetSession == _activeSession)
                                ScrollToBottom();
                        });
                    },
                    cts.Token);

                if (string.IsNullOrEmpty(assistantMsg.Content))
                {
                    assistantMsg.Content = Loc.T("（接口返回为空）", "(Empty response from API)");
                }
            }
            catch (OperationCanceledException)
            {
                if (string.IsNullOrEmpty(assistantMsg.Content))
                {
                    assistantMsg.Content = Loc.T("（已停止生成）", "(Generation stopped)");
                }
            }
            catch (Exception ex)
            {
                assistantMsg.IsError = true;
                assistantMsg.Content = string.IsNullOrEmpty(assistantMsg.Content)
                    ? Loc.T($"请求失败：{ex.Message}", $"Request failed: {ex.Message}")
                    : assistantMsg.Content + Loc.T($"\n\n[中断：{ex.Message}]", $"\n\n[Interrupted: {ex.Message}]");
            }
            finally
            {
                assistantMsg.IsStreaming = false;
                if (assistantMsg.HasReasoning)
                    assistantMsg.IsReasoningExpanded = false;
                targetSession.UpdatedAt = DateTime.Now;

                if (_activeStreams.TryGetValue(targetSession.Id, out var activeCts) && ReferenceEquals(activeCts, cts))
                    _activeStreams.Remove(targetSession.Id);
                if (GeneratingSessionOwners.TryGetValue(targetSession.Id, out var owner) && ReferenceEquals(owner, this))
                    GeneratingSessionOwners.TryRemove(targetSession.Id, out _);
                targetSession.IsGenerating = false;

                if (_sessions.Contains(targetSession))
                {
                    _storage.SaveSession(targetSession, storageDir);
                    if (targetSession != _activeSession && !IsSessionSending(targetSession))
                        _storage.UnloadSessionMessages(targetSession);
                }

                cts.Dispose();
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                {
                    UpdateComposerState();
                    if (targetSession == _activeSession)
                        ScrollToBottom();
                }
            }
        }

        private bool IsOwnedByOtherWindow(ChatSession session)
        {
            return session != null
                && GeneratingSessionOwners.TryGetValue(session.Id, out var owner)
                && !ReferenceEquals(owner, this);
        }

        private void UpdateComposerState()
        {
            bool activeSending = IsActiveSessionSending;
            bool otherWindowSending = !activeSending && IsOwnedByOtherWindow(_activeSession);
            bool blocked = activeSending || otherWindowSending;

            SendButton.IsEnabled = !blocked;
            SendButton.Visibility = activeSending ? Visibility.Collapsed : Visibility.Visible;
            NewChatButton.IsEnabled = true;
            AttachButton.IsEnabled = !blocked;
            StopButton.Visibility = activeSending ? Visibility.Visible : Visibility.Collapsed;
            ComposerHintText.Text = activeSending
                ? Loc.T("当前对话正在输出，可切换或新建其他对话...", "Generating... You can switch or start another chat.")
                : otherWindowSending
                    ? Loc.T("该对话正在其他窗口输出，完成后可继续发送", "Generating in another window. Wait until it finishes.")
                    : Loc.ComposerHintDefault;
        }

        private void StopGeneration_Click(object sender, RoutedEventArgs e)
        {
            if (_activeSession != null && _activeStreams.TryGetValue(_activeSession.Id, out var cts))
            {
                cts.Cancel();
            }
        }

        private void ScrollToBottom()
        {
            ChatScrollViewer.UpdateLayout();
            ChatScrollViewer.ScrollToEnd();
        }

        private void NewWindow_Click(object sender, RoutedEventArgs e)
        {
            var win = new MainWindow(startNewChat: true);
            if (WindowState == WindowState.Normal && !double.IsNaN(Left) && !double.IsNaN(Top))
            {
                win.WindowStartupLocation = WindowStartupLocation.Manual;
                win.Left = Left + 30;
                win.Top = Top + 30;
            }
            win.Show();
            win.Activate();
        }

        private void NewChat_Click(object sender, RoutedEventArgs e)
        {
            var session = new ChatSession();
            _sessions.Insert(0, session);
            SessionListBox.SelectedItem = session;
            SetActiveSession(session);
            _storage.SaveSession(session, _settings.ChatStorageDirectory);
            InputTextBox.Focus();
        }

        private void SessionListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (SessionListBox.SelectedItem is ChatSession selected && selected != _activeSession)
            {
                SetActiveSession(selected);
            }
        }

        private void DeleteSession_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string id)
            {
                var target = _sessions.FirstOrDefault(s => s.Id == id);
                if (target == null) return;

                if (_activeStreams.TryGetValue(target.Id, out var cts))
                {
                    cts.Cancel();
                }

                bool deletingActive = (_activeSession == target);
                if (deletingActive)
                {
                    _activeSession = null;
                }

                _sessions.Remove(target);
                _storage.DeleteSession(target, _settings.ChatStorageDirectory);

                if (_sessions.Count == 0)
                {
                    var created = new ChatSession();
                    _sessions.Add(created);
                    _storage.SaveSession(created, _settings.ChatStorageDirectory);
                }

                if (deletingActive || _activeSession == null)
                {
                    SessionListBox.SelectedIndex = 0;
                    SetActiveSession(_sessions[0]);
                }
            }
        }

        private void CopyMessage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button btn && btn.Tag is string text && !string.IsNullOrEmpty(text))
            {
                try
                {
                    Clipboard.SetText(text);
                    btn.Content = Loc.Copied;
                    _ = ResetCopyButtonTextAsync(btn);
                }
                catch
                {
                    // Ignore clipboard lock errors on Windows.
                }
            }
        }

        private async Task ResetCopyButtonTextAsync(Button btn)
        {
            await Task.Delay(1200);
            Dispatcher.Invoke(() => btn.Content = Loc.Copy);
        }

        private void Suggestion_Click(object sender, RoutedEventArgs e)
        {
            var prompt = (string)((Button)sender).Tag;
            if (!InputTextBox.Text.StartsWith(prompt, StringComparison.Ordinal))
                InputTextBox.Text = prompt + InputTextBox.Text;
            InputTextBox.CaretIndex = InputTextBox.Text.Length;
            InputTextBox.Focus();
        }

        private void ComposerToggle_Click(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.EnableThinking = ThinkingToggle.IsChecked == true;
            SaveCurrentSettings();
        }

        private void ToggleTheme_Click(object sender, RoutedEventArgs e)
        {
            var next = ThemeService.GetTheme(_settings.ThemeId).IsDark ? "light" : "dark";
            _settings.ThemeId = next;
            SaveCurrentSettings();
            ApplySelectedTheme();
            if (SystemParameters.ClientAreaAnimation && WelcomeArt.IsVisible)
                WelcomeArt.BeginAnimation(OpacityProperty, new DoubleAnimation(0.68, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
        }

        private void Window_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || e.Delta == 0) return;
            ChangeUiZoom(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
        }

        private void ZoomIn_Click(object sender, RoutedEventArgs e) => ChangeUiZoom(1);

        private void ZoomOut_Click(object sender, RoutedEventArgs e) => ChangeUiZoom(-1);

        private void ChangeUiZoom(int direction)
        {
            var current = NormalizeUiZoom(_settings.UiZoom);
            int index = 0;
            double best = double.MaxValue;
            for (int i = 0; i < UiZoomLevels.Length; i++)
            {
                double diff = Math.Abs(UiZoomLevels[i] - current);
                if (diff < best)
                {
                    best = diff;
                    index = i;
                }
            }
            index = Math.Max(0, Math.Min(UiZoomLevels.Length - 1, index + direction));
            _settings.UiZoom = UiZoomLevels[index];
            ApplyUiZoom(persist: true);
            ShowZoomToast();
        }

        private void ResetUiZoom()
        {
            _settings.UiZoom = 1.0;
            ApplyUiZoom(persist: true);
            ShowZoomToast();
        }

        private void ApplyUiZoom(bool persist = false)
        {
            _settings.UiZoom = NormalizeUiZoom(_settings.UiZoom);
            double zoom = _settings.UiZoom;
            if (ZoomScale != null)
            {
                ZoomScale.ScaleX = zoom;
                ZoomScale.ScaleY = zoom;
            }
            // Popups/tooltips render in their own windows, so they scale through a shared resource.
            var popupZoom = new ScaleTransform(zoom, zoom);
            popupZoom.Freeze();
            Application.Current.Resources["UiZoomTransform"] = popupZoom;
            // Keep the CSS-pixel layout at least 820x560 after zoom, like a browser viewport minimum.
            MinWidth = Math.Round(820 * zoom);
            MinHeight = Math.Round(560 * zoom);
            var chrome = System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            if (chrome != null)
                chrome.CaptionHeight = Math.Round(56 * zoom);
            if (UiZoomText != null)
                UiZoomText.Text = $"{Math.Round(zoom * 100):0}%";
            UpdateHeaderResponsive();
            if (persist)
                SaveCurrentSettings();
        }

        private static double NormalizeUiZoom(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) return 1.0;
            return Math.Max(UiZoomLevels[0], Math.Min(UiZoomLevels[UiZoomLevels.Length - 1], value));
        }

        private void UpdateHeaderResponsive()
        {
            if (_settings == null || TopPresetComboBox == null) return;
            double width = ActualWidth;
            if (width <= 0) return;
            double effective = width / NormalizeUiZoom(_settings.UiZoom);
            TopPresetComboBox.Visibility = effective < 760 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowZoomToast()
        {
            ZoomToastText.Text = Loc.T($"界面缩放 {Math.Round(_settings.UiZoom * 100):0}%", $"UI Zoom {Math.Round(_settings.UiZoom * 100):0}%");
            ZoomToast.Visibility = Visibility.Visible;
            ZoomToast.Opacity = 1;
            if (_zoomToastTimer == null)
            {
                _zoomToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.2) };
                _zoomToastTimer.Tick += (s, e) =>
                {
                    _zoomToastTimer.Stop();
                    ZoomToast.Visibility = Visibility.Collapsed;
                };
            }
            _zoomToastTimer.Stop();
            _zoomToastTimer.Start();
        }

        private void ThemePicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (((ListBox)sender).SelectedValue is string themeId && themeId != _settings.ThemeId)
            {
                _settings.ThemeId = ThemeService.GetTheme(themeId).Id;
                if (!SaveCurrentSettings())
                    _settings.ThemeId = AppSettings.DefaultThemeId;
                ApplySelectedTheme();
                if (SystemParameters.ClientAreaAnimation && WelcomeArt.IsVisible)
                    WelcomeArt.BeginAnimation(OpacityProperty, new DoubleAnimation(0.68, 1, TimeSpan.FromMilliseconds(180)) { FillBehavior = FillBehavior.Stop });
            }
        }

        private void ApplySelectedTheme()
        {
            var theme = ThemeService.GetTheme(_settings.ThemeId);
            _settings.ThemeId = theme.Id;
            ThemeService.ApplyTheme(_settings.ThemeId);
            SettingsThemes.SelectedValue = _settings.ThemeId;
            if (ThemeToggleGlyph != null)
            {
                ThemeToggleGlyph.Text = theme.IsDark ? "\uE706" : "\uE708";
                ThemeToggleButton.ToolTip = theme.IsDark ? Loc.T("切换到浅色", "Switch to Light") : Loc.T("切换到深色", "Switch to Dark");
            }
        }

        private void ToggleSidebar_Click(object sender, RoutedEventArgs e)
        {
            ApplySidebarState(!_settings.IsSidebarOpen);
            SaveCurrentSettings();
        }

        private void ToggleSettings_Click(object sender, RoutedEventArgs e)
        {
            bool opening = !SettingsPanel.IsVisible;
            SettingsPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            Conversation.IsEnabled = SidebarPanel.IsEnabled = !opening;
            if (opening)
            {
                if (SystemParameters.ClientAreaAnimation)
                    SettingsDrawer.RenderTransform.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(40, 0, TimeSpan.FromMilliseconds(160))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                    });
                SettingsThemes.Focus();
            }
            else
            {
                if (_isKeyVisible) ToggleKeyVisibility_Click(sender, e);
                InputTextBox.Focus();
            }
        }

        private void DismissSettings_Click(object sender, MouseButtonEventArgs e)
        {
            ToggleSettings_Click(sender, e);
        }

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (ctrl && (e.Key == Key.OemPlus || e.Key == Key.Add))
            {
                ChangeUiZoom(1);
                e.Handled = true;
                return;
            }
            if (ctrl && (e.Key == Key.OemMinus || e.Key == Key.Subtract))
            {
                ChangeUiZoom(-1);
                e.Handled = true;
                return;
            }
            if (ctrl && (e.Key == Key.D0 || e.Key == Key.NumPad0))
            {
                ResetUiZoom();
                e.Handled = true;
                return;
            }

            if (SettingsPanel.IsVisible && e.Key == Key.Escape && !NewPresetPanel.IsVisible
                && !(e.OriginalSource is ComboBox combo && combo.IsDropDownOpen))
            {
                ToggleSettings_Click(sender, e);
                e.Handled = true;
            }
            else if (!SettingsPanel.IsVisible && e.Key == Key.N && Keyboard.Modifiers == ModifierKeys.Control)
            {
                NewChat_Click(sender, e);
                e.Handled = true;
            }
        }

        private void SettingsField_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (ProtocolComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag)
            {
                if (Enum.TryParse<ProtocolType>(tag, out var protocol))
                {
                    _settings.Protocol = protocol;
                    UpdateTitleStatus();
                    SaveCurrentSettings();
                }
            }
        }

        private void SettingsText_Changed(object sender, TextChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            _settings.BaseUrl = BaseUrlBox.Text;
            _settings.CustomAppendPath = AppendPathBox.Text;
            _settings.Model = ModelBox.Text;
            _settings.SystemPrompt = SystemPromptBox.Text;
            UpdateTitleStatus();
            SaveCurrentSettings();
        }

        private void ApiKeyPassword_Changed(object sender, RoutedEventArgs e)
        {
            if (_isLoadingUi || _isKeyVisible) return;
            _settings.ApiKey = ApiKeyPasswordBox.Password;
            SaveCurrentSettings();
        }

        private void ApiKeyPlain_Changed(object sender, TextChangedEventArgs e)
        {
            if (_isLoadingUi || !_isKeyVisible) return;
            _settings.ApiKey = ApiKeyPlainBox.Text;
            SaveCurrentSettings();
        }

        private void ToggleKeyVisibility_Click(object sender, RoutedEventArgs e)
        {
            _isLoadingUi = true;
            _isKeyVisible = !_isKeyVisible;
            if (_isKeyVisible)
            {
                ApiKeyPlainBox.Text = ApiKeyPasswordBox.Password;
                ApiKeyPasswordBox.Visibility = Visibility.Collapsed;
                ApiKeyPlainBox.Visibility = Visibility.Visible;
                ToggleKeyVisBtn.Content = Loc.Hide;
            }
            else
            {
                ApiKeyPasswordBox.Password = ApiKeyPlainBox.Text;
                ApiKeyPlainBox.Visibility = Visibility.Collapsed;
                ApiKeyPasswordBox.Visibility = Visibility.Visible;
                ToggleKeyVisBtn.Content = Loc.Show;
            }
            _isLoadingUi = false;
        }

        private void ClearSystemPrompt_Click(object sender, RoutedEventArgs e)
        {
            SystemPromptBox.Text = "";
        }

        private void SystemPromptMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (SystemPromptModeComboBox.SelectedItem is ComboBoxItem item
                && item.Tag is string tag
                && bool.TryParse(tag, out var enabled))
            {
                _settings.EnableSystemPrompt = enabled;
                UpdateSystemPromptUiState();
                UpdateTitleStatus();
                SaveCurrentSettings();
            }
        }

        private void UpdateSystemPromptUiState()
        {
            var enabled = _settings.EnableSystemPrompt;
            SystemPromptBox.IsEnabled = enabled;
            SystemPromptBox.Opacity = enabled ? 1.0 : 0.45;
            ClearSystemPromptBtn.IsEnabled = enabled;
            ClearSystemPromptBtn.Opacity = enabled ? 1.0 : 0.45;
        }

        private void BrowseChatStorageDir_Click(object sender, RoutedEventArgs e)
        {
            if (HasAnyActiveStreams) return;

            var currentDir = _storage.ResolveSessionsDirectory(_settings.ChatStorageDirectory);
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = Loc.T("选择聊天记录存储文件夹", "Choose chat history storage folder"),
                SelectedPath = Directory.Exists(currentDir) ? currentDir : _storage.DefaultDataDirectory,
                ShowNewFolderButton = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
            {
                SwitchChatStorageDirectory(dialog.SelectedPath);
            }
        }

        private void ResetChatStorageDir_Click(object sender, RoutedEventArgs e)
        {
            if (HasAnyActiveStreams || string.IsNullOrWhiteSpace(_settings.ChatStorageDirectory)) return;
            SwitchChatStorageDirectory("");
        }

        private void OpenChatStorageDir_Click(object sender, RoutedEventArgs e)
        {
            var dir = _storage.ResolveSessionsDirectory(_settings.ChatStorageDirectory);
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{dir}\"")
                {
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"打开失败：{ex.Message}", $"Failed to open: {ex.Message}"));
            }
        }

        private void SwitchChatStorageDirectory(string newDir)
        {
            var normalized = string.IsNullOrWhiteSpace(newDir) ? "" : newDir.Trim();
            try
            {
                _storage.EnsureDirectoryWritable(normalized);
            }
            catch (Exception ex)
            {
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"目录不可写：{ex.Message}", $"Folder is not writable: {ex.Message}"));
                return;
            }

            var oldDir = _settings.ChatStorageDirectory;
            SaveActiveSession();

            _settings.ChatStorageDirectory = normalized;
            UpdateChatStorageUi();

            if (_storage.HasChatData(normalized))
            {
                _isLoadingUi = true;
                _activeSession = null;
                LoadSessionsIntoUi(_storage.LoadSessionSummaries(normalized));
                _isLoadingUi = false;
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T("已切换并加载目标目录记录", "Switched and loaded chats from folder"));
            }
            else
            {
                foreach (var session in _sessions)
                {
                    bool wasActive = (session == _activeSession);
                    _storage.EnsureSessionLoaded(session, oldDir);
                    _storage.SaveSession(session, normalized);
                    if (!wasActive)
                    {
                        _storage.UnloadSessionMessages(session);
                    }
                }
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T("已迁移当前记录到新文件夹", "Migrated current chats to new folder"));
            }
        }

        private void RefreshPresetControls()
        {
            var prevLoading = _isLoadingUi;
            _isLoadingUi = true;
            try
            {
                _presets.Clear();
                foreach (var preset in _settings.Presets)
                {
                    _presets.Add(preset);
                }

                TopPresetComboBox.ItemsSource = _presets;
                SettingsPresetComboBox.ItemsSource = _presets;
                TopPresetComboBox.SelectedValue = _settings.ActivePresetId;
                SettingsPresetComboBox.SelectedValue = _settings.ActivePresetId;
            }
            finally
            {
                _isLoadingUi = prevLoading;
            }
        }

        private void PresetComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingUi) return;
            if (!(sender is ComboBox combo) || !(combo.SelectedValue is string presetId)) return;

            var preset = _settings.Presets.FirstOrDefault(p => p.Id == presetId);
            if (preset == null) return;

            PresetService.ApplyPresetToSettings(preset, _settings);

            _isLoadingUi = true;
            try
            {
                ApplySettingsToInputs();
                TopPresetComboBox.SelectedValue = preset.Id;
                SettingsPresetComboBox.SelectedValue = preset.Id;
            }
            finally
            {
                _isLoadingUi = false;
            }

            UpdateTitleStatus();
            SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"已切换到预设：{preset.Name}", $"Switched preset: {preset.Name}"));
        }

        private void ShowAddPreset_Click(object sender, RoutedEventArgs e)
        {
            NewPresetPanel.Visibility = Visibility.Visible;
            var modelHint = _settings.Model?.Trim();
            NewPresetNameBox.Text = string.IsNullOrEmpty(modelHint) ? Loc.T("新预设", "New Preset") : modelHint;
            NewPresetNameBox.Focus();
            NewPresetNameBox.SelectAll();
        }

        private void ConfirmAddPreset_Click(object sender, RoutedEventArgs e)
        {
            var name = NewPresetNameBox.Text?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T("请输入预设名称", "Please enter a preset name"));
                NewPresetNameBox.Focus();
                return;
            }

            var preset = PresetService.CaptureFromSettings(_settings, name, isBuiltIn: false);
            _settings.Presets.Add(preset);
            _settings.ActivePresetId = preset.Id;

            NewPresetPanel.Visibility = Visibility.Collapsed;
            RefreshPresetControls();
            SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"已新增预设：{preset.Name}", $"Added preset: {preset.Name}"));
        }

        private void CancelAddPreset_Click(object sender, RoutedEventArgs e)
        {
            NewPresetPanel.Visibility = Visibility.Collapsed;
        }

        private void NewPresetNameBox_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                ConfirmAddPreset_Click(sender, e);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CancelAddPreset_Click(sender, e);
            }
        }

        private void UpdatePreset_Click(object sender, RoutedEventArgs e)
        {
            var preset = _settings.Presets.FirstOrDefault(p => p.Id == _settings.ActivePresetId);
            if (preset == null) return;

            PresetService.UpdatePresetFromSettings(preset, _settings);
            SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"已更新预设：{preset.Name}", $"Updated preset: {preset.Name}"));
        }

        private void DeletePreset_Click(object sender, RoutedEventArgs e)
        {
            if (_settings.Presets.Count <= 1)
            {
                SaveCurrentSettings(showNotice: true, customNotice: Loc.T("至少保留一个预设", "Keep at least one preset"));
                return;
            }

            var preset = _settings.Presets.FirstOrDefault(p => p.Id == _settings.ActivePresetId);
            if (preset == null) return;

            _settings.Presets.Remove(preset);
            var next = _settings.Presets[0];
            PresetService.ApplyPresetToSettings(next, _settings);

            _isLoadingUi = true;
            try
            {
                RefreshPresetControls();
                ApplySettingsToInputs();
            }
            finally
            {
                _isLoadingUi = false;
            }

            UpdateTitleStatus();
            SaveCurrentSettings(showNotice: true, customNotice: Loc.T($"已删除，当前切换为：{next.Name}", $"Deleted. Active preset: {next.Name}"));
        }

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            SaveCurrentSettings(showNotice: true);
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            _isLoadingUi = true;
            var currentSidebar = _settings.IsSidebarOpen;
            var oldStorageDir = _settings.ChatStorageDirectory;
            var customPresets = (_settings.Presets ?? new List<ApiPreset>())
                .Where(p => !p.IsBuiltIn)
                .ToList();
            _settings = new AppSettings
            {
                IsSidebarOpen = currentSidebar,
                ChatStorageDirectory = oldStorageDir,
                Presets = customPresets
            };
            PresetService.ResetToSingleDefaultPreset(_settings);
            ApplySelectedTheme();
            RefreshPresetControls();
            ApplySettingsToInputs();
            ApplyUiZoom();
            _isLoadingUi = false;

            UpdateTitleStatus();
            SaveCurrentSettings(showNotice: true);
        }

        private void Minimize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Minimized;
        }

        private void Maximize_Click(object sender, RoutedEventArgs e)
        {
            WindowState = WindowState.Maximized == WindowState ? WindowState.Normal : WindowState.Maximized;
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
