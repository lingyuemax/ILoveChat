namespace LiteAIChat.Services
{
    public static class Loc
    {
        public static bool IsEnglish =>
#if LANG_EN
            true;
#else
            false;
#endif

        public static string T(string zh, string en) => IsEnglish ? en : zh;

        public static string AppName => T("我爱聊天", "ILoveChat");
        public static string NewChat => T("新对话", "New Chat");
        public static string NewChatButton => T("新建对话", "New Chat");
        public static string NewChatTooltip => T("新建对话  Ctrl+N", "New Chat  Ctrl+N");
        public static string RecentChats => T("最近对话", "Recent");
        public static string ToggleThemeTooltip => T("切换浅色 / 深色", "Toggle Light / Dark");
        public static string NewWindowTooltip => T("在新窗口中打开（可并发对话）", "Open in New Window (Concurrent Chats)");
        public static string Settings => T("设置", "Settings");
        public static string SettingsTooltip => T("设置与皮肤", "Settings & Appearance");
        public static string DeleteSessionTooltip => T("删除对话", "Delete Chat");
        public static string GeneratingTooltip => T("正在输出中", "Generating...");
        public static string ToggleSidebarTooltip => T("展开或收起侧栏", "Toggle Sidebar");
        public static string SwitchPresetTooltip => T("切换接口预设", "Switch API Preset");
        public static string ModelSettingsTooltip => T("模型与协议设置", "Model & Protocol Settings");
        public static string MinimizeTooltip => T("最小化", "Minimize");
        public static string MaxRestoreTooltip => T("最大化或还原", "Maximize / Restore");
        public static string CloseTooltip => T("关闭", "Close");
        public static string DeepThinking => T("深度思考", "Deep Thinking");
        public static string DeepThinkingTooltip => T("先思考后回答，解决推理问题", "Think step-by-step before answering");
        public static string Copy => T("复制", "Copy");
        public static string Copied => T("已复制", "Copied");
        public static string CopyCodeTooltip => T("复制代码", "Copy code");
        public static string WelcomeSubtitle => T("写点什么，或者从下面选个话题开始", "Type something, or pick a starter below");
        public static string SuggestBrainstorm => T("梳理思路", "Brainstorm");
        public static string SuggestBrainstormPrompt => T("帮我梳理一下这个想法，找出关键问题和下一步行动：", "Help me structure this idea, identify key issues, and outline next steps: ");
        public static string SuggestPolish => T("润色文字", "Polish Text");
        public static string SuggestPolishPrompt => T("帮我润色这段文字，保留原意，表达自然简洁：", "Polish this text to be clear and concise while keeping the original meaning: ");
        public static string SuggestCode => T("分析代码", "Analyze Code");
        public static string SuggestCodePrompt => T("请解释这段代码的作用，并提供改进建议：", "Explain what this code does and suggest improvements: ");
        public static string RemoveAttachmentTooltip => T("移除附件", "Remove attachment");
        public static string InputPlaceholder => T("给 我爱聊天 发送消息…", "Message ILoveChat...");
        public static string AttachFileTooltip => T("添加图片、文本或代码文件", "Attach images, text, or code files");
        public static string SendTooltip => T("发送消息  Enter", "Send  Enter");
        public static string StopTooltip => T("停止生成", "Stop Generating");
        public static string ComposerHintDefault => T("Enter 发送 · Shift+Enter 换行", "Enter to send · Shift+Enter for new line");
        public static string AiDisclaimer => T("内容由 AI 生成，请仔细甄别", "AI-generated content. Please verify important info.");
        public static string CloseSettingsTooltip => T("关闭设置  Esc", "Close Settings  Esc");
        public static string ResetDefaults => T("恢复默认设置", "Reset Defaults");
        public static string SaveSettings => T("保存设置", "Save Settings");
        public static string Appearance => T("外观", "Appearance");
        public static string UiZoom => T("界面缩放", "UI Zoom");
        public static string ZoomOutTooltip => T("缩小界面  Ctrl+-", "Zoom Out  Ctrl+-");
        public static string ZoomInTooltip => T("放大界面  Ctrl+=", "Zoom In  Ctrl+=");
        public static string ZoomHint => T("按住 Ctrl 滚动鼠标滚轮，或 Ctrl + / − 缩放整个界面；Ctrl + 0 恢复 100%", "Hold Ctrl + scroll or press Ctrl + / − to zoom; Ctrl + 0 resets to 100%");
        public static string ApiPresets => T("接口预设", "API Presets");
        public static string Delete => T("删除", "Delete");
        public static string DeletePresetTooltip => T("删除所选预设", "Delete selected preset");
        public static string Update => T("更新", "Update");
        public static string UpdatePresetTooltip => T("将当前参数保存到所选预设", "Save current fields to selected preset");
        public static string AddNew => T("新增", "New");
        public static string AddNewPresetTooltip => T("将当前配置另存为新预设", "Save current config as a new preset");
        public static string Cancel => T("取消", "Cancel");
        public static string Add => T("添加", "Add");
        public static string Protocol => T("协议", "Protocol");
        public static string ModelName => T("模型名称", "Model Name");
        public static string BaseUrl => T("接口地址", "Base URL");
        public static string AppendPath => T("追加路径（可选）", "Append Path (Optional)");
        public static string ApiKey => T("API 密钥", "API Key");
        public static string Show => T("显示", "Show");
        public static string Hide => T("隐藏", "Hide");
        public static string Enabled => T("启用", "Enabled");
        public static string Disabled => T("禁用", "Disabled");
        public static string Clear => T("清空", "Clear");
        public static string SystemPrompt => T("系统提示词", "System Prompt");
        public static string ChatHistory => T("聊天记录", "Chat History");
        public static string ResetDefaultLocation => T("恢复默认位置", "Reset Default");
        public static string Open => T("打开", "Open");
        public static string Browse => T("更改", "Change");
    }
}
