using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SerialX.App.Models;

namespace SerialX.App.ViewModels;

public sealed partial class AsciiTableViewModel : ObservableObject
{
    private static readonly string[] ControlNames =
    [
        "NUL", "SOH", "STX", "ETX", "EOT", "ENQ", "ACK", "BEL",
        "BS", "TAB", "LF", "VT", "FF", "CR", "SO", "SI",
        "DLE", "DC1", "DC2", "DC3", "DC4", "NAK", "SYN", "ETB",
        "CAN", "EM", "SUB", "ESC", "FS", "GS", "RS", "US",
    ];

    private readonly AsciiEntryModel[] _all;

    [ObservableProperty] private string _filter = string.Empty;
    [ObservableProperty] private string _statusMessage = string.Empty;
    [ObservableProperty] private IReadOnlyList<AsciiEntryModel> _entries;

    public AsciiTableViewModel()
    {
        var list = new List<AsciiEntryModel>(128);
        for (int code = 0; code <= 0x7F; code++)
        {
            string character = code < 0x20 || code == 0x7F
                ? "."
                : ((char)code).ToString();
            string name = code < 0x20
                ? ControlNames[code]
                : code == 0x7F ? "DEL" : $"'{(char)code}'";
            list.Add(new AsciiEntryModel((byte)code, code.ToString("X2", CultureInfo.InvariantCulture), character, name));
        }
        _all = [.. list];
        Entries = _all;
    }

    public void ApplyFilter()
    {
        string query = (Filter ?? string.Empty).Trim();
        Entries = query.Length == 0
            ? _all
            : _all.Where(e => e.Hex.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || e.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                           || e.Character.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
    }

    public static string BuildClipboardText(AsciiEntryModel entry) => $"{entry.Hex} {entry.Character}";

    public static string CharacterFor(byte code) =>
        code is >= 0x20 and <= 0x7E ? Encoding.ASCII.GetString([code]) : ".";
}
