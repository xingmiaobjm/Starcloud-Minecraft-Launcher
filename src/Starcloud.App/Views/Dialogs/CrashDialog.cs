using System.Threading.Tasks;
using Avalonia.Controls;

namespace Starcloud.App.Views.Dialogs;

public class CrashDialog : ThemedDialog
{
    public static async Task<bool> ShowAsync(string message, Window? owner = null)
    {
        var dialog = new CrashDialog { Title = "崩溃", Content = message };
        return await dialog.ShowAsync(owner) == DialogResult.Primary;
    }
}
