using System.Globalization;
using FinancialApp.Desktop.ViewModels;
using SkiaSharp;

namespace FinancialApp.Desktop.Services;

public static class ProfitAndLossPdf
{
    public static byte[] Render(ProfitAndLossStatement statement)
    {
        using var output = new MemoryStream();
        using var document = SKDocument.CreatePdf(output) ?? throw new InvalidOperationException("PDF unavailable.");
        using var regular = SKTypeface.FromFamilyName(null, SKFontStyle.Normal);
        using var bold = SKTypeface.FromFamilyName(null, SKFontStyle.Bold);
        using var paint = new SKPaint { IsAntialias = true };
        const string ink = "#122436", muted = "#506479", teal = "#087868";
        var resultColor = statement.IsLoss ? "#A73732" : teal;
        var shareX = statement.Comparing ? 289 : 414;
        var page = 0;
        float y = 0;
        SKCanvas canvas = null!;

        void Fill(float top, float height, string color, float left = 36, float width = 540)
        {
            paint.Color = SKColor.Parse(color);
            canvas.DrawRect(left, top, width, height, paint);
        }

        void Label(string text, float x, float baseline, float size, float width,
            string color = ink, bool strong = false, bool right = false)
        {
            using var font = new SKFont(strong ? bold : regular, size);
            var measured = font.MeasureText(text);
            if (measured > width)
            {
                font.Size *= width / measured;
            }

            paint.Color = SKColor.Parse(color);
            canvas.DrawText(text, x, baseline, right ? SKTextAlign.Right : SKTextAlign.Left, font, paint);
        }

        void BeginPage()
        {
            if (page++ > 0)
            {
                document.EndPage();
            }

            canvas = document.BeginPage(612, 792);
            Label("TitusBooks", 36, 43, 12, 110, teal, true);
            Label(statement.Company, 576, 43, 12, 410, ink, true, true);
            Label("Profit and Loss", 36, 81, 24, 300, ink, true);
            Label(statement.Context, 576, 80, 10, 210, muted, right: true);
            Label(statement.Period, 36, 103, 11, 230);
            Label(statement.Comparison, 576, 103, 10, 300, muted, right: true);
            Fill(748, 1, "#CBD5E1");
            Label("TitusBooks   /   Posted journal entries", 36, 766, 9, 360, muted);
            Label($"Page {page}", 576, 766, 9, 100, muted, right: true);

            y = 122;
            if (page == 1)
            {
                Fill(y, 63, ink);
                var x = 48;
                foreach (var line in new[] { statement.Income, statement.Expenses, statement.Net })
                {
                    Label(line.Name, x, y + 20, 10, 155, "#DCE9EF");
                    Label(line.Value, x, y + 45, 16, 155, "#FFFFFF", true);
                    x += 164;
                }
                Label("Margin", 564, y + 20, 10, 59, "#DCE9EF", right: true);
                Label(statement.Net.Share, 564, y + 45, 12, 59, "#FFFFFF", true, true);
                y += 81;
            }

            Label("ACCOUNT", 46, y + 14, 9, 120, muted, true);
            Label("% INCOME", shareX, y + 14, 9, 66, muted, true, true);
            if (statement.Comparing)
            {
                Label("LAST YEAR", 380, y + 14, 9, 85, muted, true, true);
                Label("CHANGE", 470, y + 14, 9, 85, muted, true, true);
            }
            Label("CURRENT", 566, y + 14, 9, 88, muted, true, true);
            y += 24;
        }

        using var nameFont = new SKFont(regular, 10);
        IEnumerable<string> WrapName(string name)
        {
            var width = shareX - 120;
            var line = "";
            foreach (var element in StringInfo.ParseCombiningCharacters(name))
            {
                var next = StringInfo.GetNextTextElement(name, element);
                if (nameFont.MeasureText(line + next) > width)
                {
                    var split = line.LastIndexOf(' ');
                    if (split <= 0)
                    {
                        split = line.Length;
                    }
                    yield return line[..split];
                    line = line[split..].TrimStart();
                }
                line += next;
            }

            yield return line;
        }

        BeginPage();
        string section = "";
        foreach (var line in statement.Rows)
        {
            var net = ReferenceEquals(line, statement.Net);
            var names = WrapName(line.Name).ToArray();
            var height = 28 + 13 * (names.Length - 1);
            if (y + height + (line.IsTotal && !net ? 28 : 0) > 734)
            {
                BeginPage();
                if (!line.IsTotal)
                {
                    Label(section + " (continued)", 46, y + 16, 10, 200, teal, true);
                    y += 24;
                }
            }

            if (line.IsTotal)
            {
                section = line.Name;
                Fill(y, 28, net ? resultColor : "#EAF1F5");
            }
            else
            {
                Fill(y + height - 1, 0.6f, "#DCE4EB");
                Fill(y + 19, 2, "#92CFC1", shareX - 55, (float)line.Bar * 0.55f);
            }

            var color = net ? "#FFFFFF" : ink;
            for (var i = 0; i < names.Length; i++)
            {
                Label(names[i], line.IsTotal ? 46 : 56, y + 18 + i * 13, 10, shareX - 120, color, line.IsTotal);
            }

            Label(line.Share, shareX, y + 16, 9, 60, color, line.IsTotal, true);
            Label(line.LastYear, 380, y + 18, 10, 84, color, line.IsTotal, true);
            Label(line.Change, 470, y + 18, 10, 84, color, line.IsTotal, true);
            Label(line.Value, 566, y + 18, 10, 90, color, true, true);
            y += height;
        }

        if (statement.Empty)
        {
            Label("No income or expense activity in the selected period.", 46, y + 24, 10, 510, muted);
        }

        document.EndPage();
        document.Close();
        return output.ToArray();
    }
}
