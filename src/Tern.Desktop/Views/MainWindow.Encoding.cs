using System.Text;
using Avalonia.Automation;
using Avalonia.Controls;
using Tern.App.Documents;
using Tern.Domain.Text;
using Tern.Filesystem;

namespace Tern.Desktop.Views;

public partial class MainWindow
{
    private sealed class EncodingChoices(EncodingOption[] options, TextFileFormat current, List<string> recent, bool reopen)
    {
        public bool Advanced { get; set; }
        public string? Region { get; set; }
        private static string Group(EncodingOption option) => option.Name.Split('(', '·')[0].Trim();
        public string[] Groups => ["All languages", .. options.Select(Group).Distinct().Order()];
        private static string Key(EncodingOption option) => $"{option.CodePage}/{option.HasBom}";
        public void Remember(EncodingOption option)
        {
            recent.Remove(Key(option));
            recent.Insert(0, Key(option));
            if (recent.Count > 3) recent.RemoveRange(3, recent.Count - 3);
        }

        public PickerItem[] Filter(string query)
        {
            // A code page is an identifier. CP 932 must not also select CP 20932.
            var number = query.Trim().TrimEnd('·').TrimEnd();
            if (number.StartsWith("CP", StringComparison.OrdinalIgnoreCase)) number = number[2..].TrimStart();
            var exactPage = int.TryParse(number, System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out var page) && options.Any(o => o.CodePage == page);
            var words = query.Split(' ', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var rows = new List<PickerItem>();
            foreach (var option in options)
            {
                if (exactPage && option.CodePage != page) continue;
                var selected = current.Encoding == option.Kind && current.HasBom == option.HasBom;
                var used = recent.Contains(Key(option));
                var common = option.CodePage switch
                {
                    65001 when !option.HasBom => "Recommended for modern documents and international text.",
                    65001 => "For programs that require a UTF-8 signature (BOM).",
                    1200 when option.HasBom => "For programs that require UTF-16 with a signature.",
                    1252 => "For older Western European Windows documents.",
                    _ => null
                };
                if (!Advanced && words.Length == 0 && common is null && !used && !selected && option != options[0]) continue;
                if (Advanced && Region is not null && Group(option) != Region) continue;
                var title = (current with { Encoding = option.Kind, HasBom = option.HasBom }).EncodingDisplayName;
                if (!exactPage && words.Length > 0)
                {
                    var keywords = title + " " + option.Name;
                    if (!words.All(word => keywords.Contains(word, StringComparison.OrdinalIgnoreCase))) continue;
                }
                var detail = Advanced || words.Length > 0 ? option.Name : common ?? Group(option);
                if (exactPage) (title, detail) = (option.Name, title);
                if (reopen && TextEncodingIds.SupportsBom(option.Kind))
                    detail = (exactPage ? detail : option.Name) + " · Signature detected on read";
                rows.Add(new PickerItem(title, detail, selected ? "✓ Current" : used ? "Recent" : "", option));
            }
            return rows.ToArray();
        }
    }

    private void ConfigureEncodingPicker(QuickPicker picker, DocumentTab tab, EncodingChoices catalog, bool reopen)
    {
        var more = new Button { Content = "More encodings" };
        var language = new ComboBox { ItemsSource = catalog.Groups, SelectedIndex = 0, IsVisible = false, MaxWidth = 250 };
        AutomationProperties.SetName(language, "Language or region");
        picker.Options(more);
        picker.Options(language);
        picker.Input.PlaceholderText = "Search all encodings by name, language or code page…";
        more.Click += (_, _) =>
        {
            language.IsVisible = catalog.Advanced = !catalog.Advanced;
            more.Content = catalog.Advanced ? "Common encodings" : "More encodings";
            if (!catalog.Advanced) { language.SelectedIndex = 0; picker.Input.Text = ""; }
            picker.RefreshResults();
            picker.Input.Focus();
        };
        language.SelectionChanged += (_, _) =>
        {
            catalog.Region = language.SelectedIndex > 0 ? language.SelectedItem as string : null;
            picker.RefreshResults();
        };
        var note = GuideParts.Body("");
        AutomationProperties.SetLiveSetting(note, AutomationLiveSetting.Polite);
        var utf8 = new Button { Content = "Use UTF-8", IsVisible = false };
        utf8.Click += (_, _) =>
        {
            language.SelectedIndex = 0;
            picker.Input.Text = "";
            picker.Results.SelectedItem = picker.Results.Items.OfType<PickerItem>()
                .First(r => r.Payload is EncodingOption { Kind: TextEncodingKind.Utf8, HasBom: false });
        };
        picker.Footer(note);
        picker.Footer(utf8);
        picker.Confirm(reopen ? "Reopen with selection" : "Apply on next save");
        var text = tab.CurrentText;
        var path = tab.FilePath;
        CancellationTokenSource? check = null;
        picker.DetachedFromVisualTree += (_, _) => check?.Cancel();
        picker.Results.SelectionChanged += (_, _) => Check();
        Check();

        async void Check()
        {
            check?.Cancel();
            utf8.IsVisible = false;
            note.Text = "";
            if (picker.Results.SelectedItem is not PickerItem { Payload: EncodingOption option }) return;
            using var work = new CancellationTokenSource();
            check = work;
            var token = work.Token;
            try
            {
                note.Text = reopen ? "Reading a preview…" : "Checking compatibility…";
                await Task.Delay(100, token);
                if (reopen && path is not null)
                {
                    var sample = await Task.Run(async () =>
                    {
                        if (CloudFiles.IsOnlineOnly(path)) return "Preview unavailable for an online-only file.";
                        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
                            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
                        var bytes = new byte[Math.Min(file.Length, 16384)];
                        await file.ReadExactlyAsync(bytes, token);
                        var result = TextFileCodec.Decode(bytes, option.Kind);
                        return "Current    " + Sample(text) + "\nSelected   " + Sample(result.Text)
                            + "\nReopen checks the entire file before replacing the current text.";
                    }, token);
                    if (!token.IsCancellationRequested) note.Text = sample;
                }
                else
                {
                    var problem = await Task.Run(() => CompatibilityProblem(text, option.Kind, token), token);
                    if (token.IsCancellationRequested) return;
                    utf8.IsVisible = problem is not null && option.Kind != TextEncodingKind.Utf8;
                    note.Text = problem ?? "All characters can be saved. This choice takes effect on the next save.";
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) { if (!token.IsCancellationRequested) note.Text = "Preview unavailable. " + _shell.PlainProblem(ex); }
            finally { if (check == work) check = null; }
        }

        static string Sample(string value) => string.Concat(value.Take(130).Select(c => char.IsControl(c) ? ' ' : c));
    }

    private static string? CompatibilityProblem(string text, TextEncodingKind kind, CancellationToken token)
    {
        if (TextFileCodec.CanRepresent(text, kind)) return null;
        var examples = new HashSet<string>();
        var encoding = Encoding.GetEncoding(TextEncodingIds.GetCodePage(kind), EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
        try { encoding.GetByteCount(text); }
        catch (EncoderFallbackException ex)
        {
            var start = Math.Clamp(ex.Index, 0, text.Length);
            foreach (var rune in text.AsSpan(start, Math.Min(256, text.Length - start)).EnumerateRunes())
            {
                token.ThrowIfCancellationRequested();
                if (!TextFileCodec.CanRepresent(rune.ToString(), kind)) examples.Add(rune.ToString());
                if (examples.Count == 4) break;
            }
        }
        return "Some characters cannot be saved. Your text will be kept." +
            (examples.Count == 0 ? "" : " Examples: " + string.Join("  ", examples));
    }
}
