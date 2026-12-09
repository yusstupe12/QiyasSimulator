using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;
using QiyasSimulator.Core.Utilities;
using WpfMath.Controls;
using WpfMath.Parsers;

namespace QiyasSimulator.App.Controls;

/// <summary>
/// Native DirectWrite WPF math &amp; Arabic prose renderer using Tahoma / Arial / Segoe UI.
/// Converts all digits to Eastern Arabic (٠-٩) with ZERO missing-glyph boxes, renders
/// fractions (\frac{a}{b}), exponents (^{n}), subscripts (_{n}), and roots (\sqrt{x})
/// natively in DirectWrite vector UI, and falls back to WpfMath only for advanced LaTeX
/// constructs (\sum, \int, \begin, \lim).
/// </summary>
public sealed partial class ArabicMathPanel : TextBlock
{
    public static readonly DependencyProperty MathTextProperty = DependencyProperty.Register(
        nameof(MathText),
        typeof(string),
        typeof(ArabicMathPanel),
        new FrameworkPropertyMetadata(string.Empty, OnContentChanged));

    private static readonly Regex MathSegmentRegex = CreateMathRegex();
    private static readonly FontFamily DirectWriteMathFont = new("Tahoma, Arial, Segoe UI");

    private static readonly string[] AdvancedLatexTriggers =
    [
        @"\sum", @"\int", @"\prod", @"\lim", @"\begin{", @"\matrix", @"\binom", @"\overbrace"
    ];

    static ArabicMathPanel()
    {
        FontSizeProperty.OverrideMetadata(
            typeof(ArabicMathPanel),
            new FrameworkPropertyMetadata(16.0, OnContentChanged));

        ForegroundProperty.OverrideMetadata(
            typeof(ArabicMathPanel),
            new FrameworkPropertyMetadata(Brushes.Black, OnContentChanged));
    }

    public ArabicMathPanel()
    {
        FlowDirection = FlowDirection.RightToLeft;
        FontFamily = DirectWriteMathFont;
        TextWrapping = TextWrapping.Wrap;
        LineStackingStrategy = LineStackingStrategy.MaxHeight;
    }

    public string MathText
    {
        get => (string)GetValue(MathTextProperty);
        set => SetValue(MathTextProperty, value);
    }

    private static void OnContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ArabicMathPanel ctrl)
            ctrl.RebuildInlines();
    }

    private void RebuildInlines()
    {
        Inlines.Clear();

        string source = MathText;
        if (string.IsNullOrEmpty(source))
            return;

        int cursor = 0;
        var matches = MathSegmentRegex.Matches(source);

        foreach (Match match in matches)
        {
            if (match.Index > cursor)
            {
                AppendProseSegment(source[cursor..match.Index]);
            }

            bool isDisplay = match.Groups[1].Success;
            string latex = (isDisplay ? match.Groups[1].Value : match.Groups[2].Value).Trim();

            if (!string.IsNullOrEmpty(latex))
            {
                if (isDisplay && Inlines.Count > 0)
                    Inlines.Add(new LineBreak());

                AppendMathSegment(latex, isDisplay);

                if (isDisplay)
                    Inlines.Add(new LineBreak());
            }

            cursor = match.Index + match.Length;
        }

        if (cursor < source.Length)
        {
            AppendProseSegment(source[cursor..]);
        }
    }

    private void AppendProseSegment(string text)
    {
        string localized = ArabicDigits.Convert(text);
        string[] lines = localized.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Length > 0)
                Inlines.Add(new Run(lines[i]));
            if (i < lines.Length - 1)
                Inlines.Add(new LineBreak());
        }
    }

    private void AppendMathSegment(string latex, bool isDisplay)
    {
        // Only fall back to WpfMath for advanced LaTeX commands (using ASCII digits so WpfMath never shows □□)
        if (NeedsAdvancedWpfMath(latex))
        {
            try
            {
                string asciiLatex = ArabicDigits.ToAscii(latex);
                _ = WpfTeXFormulaParser.Instance.Parse(asciiLatex);
                var formula = new FormulaControl
                {
                    Formula = asciiLatex,
                    Scale = Math.Max(12.0, FontSize * (isDisplay ? 1.3 : 1.1)),
                    Foreground = Foreground,
                    FlowDirection = FlowDirection.LeftToRight,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(3, 0, 3, 0)
                };
                Inlines.Add(new InlineUIContainer(formula) { BaselineAlignment = BaselineAlignment.Center });
                return;
            }
            catch
            {
                // Fall through to native DirectWrite renderer
            }
        }

        double mathFontSize = isDisplay ? FontSize * 1.12 : FontSize;
        bool containsArabicLetters = ContainsArabicLetters(latex);
        var visual = BuildNativeMathExpression(latex, mathFontSize, containsArabicLetters);

        var host = new Border
        {
            Child = visual,
            FlowDirection = containsArabicLetters ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = isDisplay ? new Thickness(4, 6, 4, 6) : new Thickness(3, 0, 3, 0)
        };

        Inlines.Add(new InlineUIContainer(host) { BaselineAlignment = BaselineAlignment.Center });
    }

    private FrameworkElement BuildNativeMathExpression(string expr, double fontSize, bool rtlExpr)
    {
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            FlowDirection = rtlExpr ? FlowDirection.RightToLeft : FlowDirection.LeftToRight
        };

        int i = 0;
        var textBuffer = new StringBuilder();

        void FlushBuffer()
        {
            if (textBuffer.Length == 0) return;
            string s = ArabicDigits.Convert(textBuffer.ToString());
            textBuffer.Clear();
            row.Children.Add(new TextBlock
            {
                Text = s,
                FontFamily = DirectWriteMathFont,
                FontSize = fontSize,
                Foreground = Foreground,
                VerticalAlignment = VerticalAlignment.Center
            });
        }

        while (i < expr.Length)
        {
            if (expr[i] == '\\')
            {
                string cmd = ReadCommand(expr, ref i);
                switch (cmd)
                {
                    case "frac":
                    {
                        FlushBuffer();
                        string num = ReadBracedOrSingle(expr, ref i);
                        string den = ReadBracedOrSingle(expr, ref i);
                        row.Children.Add(BuildFraction(num, den, fontSize, rtlExpr));
                        break;
                    }
                    case "sqrt":
                    {
                        FlushBuffer();
                        string? rootIndex = ReadOptionalBracketed(expr, ref i);
                        string rad = ReadBracedOrSingle(expr, ref i);
                        row.Children.Add(BuildRadical(rad, fontSize, rtlExpr, rootIndex));
                        break;
                    }
                    case "text":
                    {
                        string inner = ReadBracedOrSingle(expr, ref i);
                        textBuffer.Append(inner);
                        break;
                    }
                    case "pi": textBuffer.Append(rtlExpr ? "ط" : "π"); break;
                    case "times": textBuffer.Append(" × "); break;
                    case "cdot": textBuffer.Append(" · "); break;
                    case "div": textBuffer.Append(" ÷ "); break;
                    case "pm": textBuffer.Append(" ± "); break;
                    case "neq": textBuffer.Append(" ≠ "); break;
                    case "le":
                    case "leq": textBuffer.Append(" ≤ "); break;
                    case "ge":
                    case "geq": textBuffer.Append(" ≥ "); break;
                    case "approx": textBuffer.Append(" ≈ "); break;
                    case "Rightarrow": textBuffer.Append(" ⇐ "); break;
                    case "Leftarrow": textBuffer.Append(" ⇒ "); break;
                    case "circ": textBuffer.Append('°'); break;
                    case "angle": textBuffer.Append('∠'); break;
                    case "%": textBuffer.Append('٪'); break;
                    case "left":
                    case "right":
                        // Skip sizing directives; keep the bracket that follows
                        break;
                    case ",":
                    case ";":
                    case " ":
                        textBuffer.Append(' ');
                        break;
                    default:
                        if (!string.IsNullOrEmpty(cmd))
                            textBuffer.Append(cmd);
                        break;
                }
            }
            else if (expr[i] == '^')
            {
                FlushBuffer();
                i++;
                string sup = ReadBracedOrSingle(expr, ref i);
                if (sup == @"\circ")
                {
                    textBuffer.Append('°');
                }
                else
                {
                    var supEl = BuildNativeMathExpression(sup, Math.Max(10.0, fontSize * 0.72), ContainsArabicLetters(sup));
                    supEl.VerticalAlignment = VerticalAlignment.Top;
                    supEl.Margin = new Thickness(1, -fontSize * 0.22, 1, 0);
                    row.Children.Add(supEl);
                }
            }
            else if (expr[i] == '_')
            {
                FlushBuffer();
                i++;
                string sub = ReadBracedOrSingle(expr, ref i);
                var subEl = BuildNativeMathExpression(sub, Math.Max(10.0, fontSize * 0.72), ContainsArabicLetters(sub));
                subEl.VerticalAlignment = VerticalAlignment.Bottom;
                subEl.Margin = new Thickness(1, 0, 1, -fontSize * 0.16);
                row.Children.Add(subEl);
            }
            else if (expr[i] is '{' or '}')
            {
                i++;
            }
            else
            {
                textBuffer.Append(expr[i]);
                i++;
            }
        }

        FlushBuffer();
        return row;
    }

    private FrameworkElement BuildFraction(string numerator, string denominator, double fontSize, bool rtlExpr)
    {
        double smallSize = Math.Max(11.0, fontSize * 0.84);
        var stack = new StackPanel
        {
            Orientation = Orientation.Vertical,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(4, 0, 4, 0)
        };

        var numEl = BuildNativeMathExpression(numerator, smallSize, rtlExpr || ContainsArabicLetters(numerator));
        numEl.HorizontalAlignment = HorizontalAlignment.Center;
        numEl.Margin = new Thickness(3, 0, 3, 1);

        var bar = new Border
        {
            Height = 1.2,
            Background = Foreground,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(0, 1, 0, 1)
        };

        var denEl = BuildNativeMathExpression(denominator, smallSize, rtlExpr || ContainsArabicLetters(denominator));
        denEl.HorizontalAlignment = HorizontalAlignment.Center;
        denEl.Margin = new Thickness(3, 1, 3, 0);

        stack.Children.Add(numEl);
        stack.Children.Add(bar);
        stack.Children.Add(denEl);
        return stack;
    }

    private FrameworkElement BuildRadical(string inner, double fontSize, bool rtlExpr, string? rootIndex = null)
    {
        // Always lay out radical glyph LTR so the check stroke connects smoothly into the top overline
        var grid = new Grid
        {
            FlowDirection = FlowDirection.LeftToRight,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(3, 0, 3, 0)
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var radicalGlyph = new Path
        {
            Data = Geometry.Parse("M 0,11 L 3,11 L 6,19 L 11,1 L 14,1"),
            Stroke = Foreground,
            StrokeThickness = 1.5,
            StrokeLineJoin = PenLineJoin.Round,
            Stretch = Stretch.Fill,
            Width = Math.Max(10, fontSize * 0.65),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        Grid.SetColumn(radicalGlyph, 0);

        var innerVisual = BuildNativeMathExpression(inner, fontSize * 0.95, rtlExpr || ContainsArabicLetters(inner));
        var overlineBox = new Border
        {
            BorderBrush = Foreground,
            BorderThickness = new Thickness(0, 1.4, 0, 0),
            Padding = new Thickness(3, 1, 3, 0),
            Child = innerVisual
        };
        Grid.SetColumn(overlineBox, 1);

        grid.Children.Add(radicalGlyph);
        grid.Children.Add(overlineBox);

        if (!string.IsNullOrWhiteSpace(rootIndex))
        {
            var idxText = new TextBlock
            {
                Text = ArabicDigits.Convert(rootIndex),
                FontFamily = DirectWriteMathFont,
                FontSize = Math.Max(9.0, fontSize * 0.58),
                Foreground = Foreground,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -3, 0, 0)
            };
            Grid.SetColumn(idxText, 0);
            grid.Children.Add(idxText);
        }

        return grid;
    }

    private static string? ReadOptionalBracketed(string s, ref int i)
    {
        int saved = i;
        while (i < s.Length && s[i] == ' ') i++;
        if (i < s.Length && s[i] == '[')
        {
            i++;
            int start = i;
            while (i < s.Length && s[i] != ']') i++;
            string val = s[start..i];
            if (i < s.Length && s[i] == ']') i++;
            return val;
        }
        i = saved;
        return null;
    }

    private static string ReadCommand(string s, ref int i)
    {
        i++; // skip '\'
        if (i >= s.Length) return string.Empty;
        if (!char.IsLetter(s[i]))
        {
            return s[i++].ToString();
        }
        int start = i;
        while (i < s.Length && char.IsLetter(s[i])) i++;
        return s[start..i];
    }

    private static string ReadBracedOrSingle(string s, ref int i)
    {
        while (i < s.Length && s[i] == ' ') i++;
        if (i >= s.Length) return string.Empty;

        if (s[i] == '{')
        {
            i++;
            int depth = 1;
            int start = i;
            while (i < s.Length && depth > 0)
            {
                if (s[i] == '{') depth++;
                else if (s[i] == '}') depth--;
                if (depth > 0) i++;
            }
            string inner = s[start..i];
            if (i < s.Length && s[i] == '}') i++;
            return inner;
        }

        if (s[i] == '\\')
        {
            int start = i;
            _ = ReadCommand(s, ref i);
            return s[start..i];
        }

        return s[i++].ToString();
    }

    private static bool ContainsArabicLetters(string text)
    {
        foreach (char c in text)
        {
            if (c is >= '\u0621' and <= '\u064A')
                return true;
        }
        return false;
    }

    private static bool NeedsAdvancedWpfMath(string latex)
    {
        foreach (string trigger in AdvancedLatexTriggers)
        {
            if (latex.Contains(trigger, StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    [GeneratedRegex(@"\$\$(.+?)\$\$|\$([^$\r\n]+?)\$", RegexOptions.Singleline)]
    private static partial Regex CreateMathRegex();
}
