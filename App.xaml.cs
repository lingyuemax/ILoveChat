using System.Windows;
using LiteAIChat.Models;
using LiteAIChat.Services;

namespace LiteAIChat
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ThemeService.ApplyTheme(AppSettings.DefaultThemeId);
        }
    }
}
