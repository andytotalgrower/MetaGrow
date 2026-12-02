namespace MetaGrow.Web.Services;

/// <summary>Arial measurements shared by amount-column widths and their printed row-height estimates.</summary>
internal static class SoilReportAmountTextMetrics
{
    // ASCII 32-126 advance widths in thousandths of an em, measured from the regular and
    // bold Arial fonts used by the verified print proof. No native font library is needed at runtime.
    private static readonly ushort[] _regularAdvances =
    [
        278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,
        556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
        1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,
        667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
        333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,
        556,556,333,500,278,556,500,722,500,500,500,334,260,334,584
    ];
    private static readonly ushort[] _boldAdvances =
    [
        278,333,474,556,556,889,722,238,333,333,389,584,278,333,278,278,
        556,556,556,556,556,556,556,556,556,556,333,333,584,584,584,611,
        975,722,722,722,722,667,611,778,722,278,556,722,611,833,722,778,
        667,778,722,667,611,722,667,944,667,667,611,333,278,333,584,556,
        333,556,611,556,611,556,333,611,611,278,278,556,278,889,611,611,
        611,611,389,556,333,611,556,778,556,556,500,389,280,389,584
    ];

    public static double Width(string text, double fontSize = SoilReportPrintLayout._amountPrintFontSize, bool bold = false) =>
        text.Sum(character => Advance(character, bold)) * fontSize * 25.4 / (72 * 1000);

    public static int Lines(string text, double width, bool bold = false)
    {
        // Match normal HTML word wrapping, with overflow-wrap:anywhere for an unbroken long label.
        // Measuring the label's actual bold face avoids unnecessary continuation pages for dense tables.
        var lines = 1;
        var used = 0d;
        var space = Width(" ", bold: bold);
        foreach (var word in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (used > 0 && used + space + Width(word, bold: bold) > width) { lines++; used = 0; }
            if (used > 0) used += space;
            foreach (var character in word)
            {
                var next = Advance(character, bold) * SoilReportPrintLayout._amountPrintFontSize * 25.4 / (72 * 1000);
                if (used > 0 && used + next > width) { lines++; used = 0; }
                used += next;
            }
        }
        return lines;
    }

    private static int Advance(char character, bool bold) => character switch
    {
        >= ' ' and <= '~' => (bold ? _boldAdvances : _regularAdvances)[character - ' '],
        '\r' or '\n' or '\t' => 278,
        '\u2013' => 556,
        '\u2014' => 1000,
        // Leave a full em for other scripts/symbols instead of underestimating unfamiliar labels.
        _ => 1000
    };
}
