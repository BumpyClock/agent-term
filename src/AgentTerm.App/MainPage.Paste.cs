using System;
using System.Threading.Tasks;
using AgentTerm.Terminal;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;

namespace AgentTerm_App;

public sealed partial class MainPage
{
    private bool _pasteDialogOpen;

    private async Task PasteAsync(TerminalSession session)
    {
        if (!CanPaste(session)) return;
        try
        {
            var content = Clipboard.GetContent();
            if (!content.Contains(StandardDataFormats.Text)) return;
            await PasteTextAsync(session, await content.GetTextAsync());
        }
        catch (Exception exception) { ShowClipboardFailure(exception); }
    }

    private bool CanPaste(TerminalSession session) =>
        _session == session && _state == SessionState.Running && _viewActive && !_surfaceOpen && !_pasteDialogOpen;

    internal async Task PasteTextAsync(TerminalSession session, string text)
    {
        if (!CanPaste(session)) return;
        if (!await session.DispatchAsync(owner => owner.TryPasteFromClipboard(text)))
        {
            if (!CanPaste(session) || Terminal.XamlRoot is not { } root) return;
            _pasteDialogOpen = true;
            try
            {
                if (!await ConfirmPasteAsync(root, text)) return;
            }
            finally
            {
                _pasteDialogOpen = false;
                if (CanPaste(session)) FocusTerminal();
            }
            if (!CanPaste(session)) return;
            await session.DispatchAsync(owner => owner.TryPasteFromClipboard(text, allowUnsafe: true));
        }
        if (CanPaste(session)) RefreshLocalInput(session);
    }

    private static async Task<bool> ConfirmPasteAsync(XamlRoot root, string text)
    {
        const int maxPreviewLength = 4096;
        var truncated = text.Length > maxPreviewLength;
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(new TextBlock
        {
            Text = truncated
                ? "Pasting this text can run commands. Only the beginning is shown below."
                : "Pasting this text can run commands in the terminal.",
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(new ScrollViewer
        {
            MaxHeight = 240,
            Content = new TextBlock
            {
                Text = truncated ? text[..maxPreviewLength] : text,
                TextWrapping = TextWrapping.Wrap,
                FontFamily = new FontFamily("Cascadia Mono, Consolas")
            }
        });
        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Paste into the terminal?",
            Content = body,
            PrimaryButtonText = "Paste",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
}
