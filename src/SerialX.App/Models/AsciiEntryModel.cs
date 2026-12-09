using System.Globalization;

namespace SerialX.App.Models;

public sealed record AsciiEntryModel(byte Code, string Hex, string Character, string Name)
{
    public string DecimalText => Code.ToString(CultureInfo.InvariantCulture);

    public string Octal => Convert.ToString(Code, 8).PadLeft(3, '0');

    public string Binary => Convert.ToString(Code, 2).PadLeft(8, '0');
}
