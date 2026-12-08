using System;
using System.Globalization;

namespace FrogHub.Services;

/// <summary>
/// Safe recursive-descent arithmetic/scientific expression evaluator for instant "= ..." HUD calculations.
/// Supports +, -, *, /, %, ^, parentheses, pi, e, sqrt, sin, cos, tan, abs, ln, log, round, floor, ceil.
/// </summary>
public static class MathExpressionEvaluator
{
    public static bool TryEvaluate(string? input, out double result, out string formatted)
    {
        result = 0;
        formatted = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var expr = input.Trim();
        if (expr.StartsWith('='))
        {
            expr = expr[1..].Trim();
        }

        if (string.IsNullOrWhiteSpace(expr))
        {
            return false;
        }

        try
        {
            var parser = new Parser(expr);
            var value = parser.ParseExpression();
            parser.SkipWhitespace();
            if (!parser.IsAtEnd || double.IsNaN(value) || double.IsInfinity(value))
            {
                return false;
            }

            result = value;
            formatted = Math.Abs(value - Math.Round(value)) < 1e-10
                ? Math.Round(value).ToString("0", CultureInfo.InvariantCulture)
                : value.ToString("G10", CultureInfo.InvariantCulture);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private sealed class Parser
    {
        private readonly string _text;
        private int _pos;

        public Parser(string text)
        {
            _text = text;
        }

        public bool IsAtEnd => _pos >= _text.Length;

        public void SkipWhitespace()
        {
            while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
            {
                _pos++;
            }
        }

        public double ParseExpression()
        {
            var left = ParseTerm();
            while (true)
            {
                SkipWhitespace();
                if (Match('+')) left += ParseTerm();
                else if (Match('-')) left -= ParseTerm();
                else break;
            }

            return left;
        }

        private double ParseTerm()
        {
            var left = ParsePower();
            while (true)
            {
                SkipWhitespace();
                if (Match('*') || Match('×')) left *= ParsePower();
                else if (Match('/') || Match('÷'))
                {
                    var right = ParsePower();
                    if (Math.Abs(right) < 1e-15) throw new DivideByZeroException();
                    left /= right;
                }
                else if (Match('%'))
                {
                    var right = ParsePower();
                    if (Math.Abs(right) < 1e-15) throw new DivideByZeroException();
                    left %= right;
                }
                else break;
            }

            return left;
        }

        private double ParsePower()
        {
            var left = ParseUnary();
            SkipWhitespace();
            if (Match('^'))
            {
                var right = ParsePower();
                return Math.Pow(left, right);
            }

            return left;
        }

        private double ParseUnary()
        {
            SkipWhitespace();
            if (Match('+')) return ParseUnary();
            if (Match('-')) return -ParseUnary();
            return ParsePrimary();
        }

        private double ParsePrimary()
        {
            SkipWhitespace();
            if (Match('('))
            {
                var inside = ParseExpression();
                SkipWhitespace();
                if (!Match(')')) throw new FormatException("Missing closing parenthesis.");
                return inside;
            }

            if (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] is '.' or ','))
            {
                return ParseNumber();
            }

            if (_pos < _text.Length && char.IsLetter(_text[_pos]))
            {
                var start = _pos;
                while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_'))
                {
                    _pos++;
                }

                var ident = _text[start.._pos].ToLowerInvariant();
                SkipWhitespace();
                if (Match('('))
                {
                    var arg = ParseExpression();
                    SkipWhitespace();
                    if (!Match(')')) throw new FormatException("Missing function closing parenthesis.");
                    return ident switch
                    {
                        "sqrt" => Math.Sqrt(arg),
                        "sin" => Math.Sin(arg),
                        "cos" => Math.Cos(arg),
                        "tan" => Math.Tan(arg),
                        "abs" => Math.Abs(arg),
                        "ln" => Math.Log(arg),
                        "log" => Math.Log10(arg),
                        "round" => Math.Round(arg),
                        "floor" => Math.Floor(arg),
                        "ceil" => Math.Ceiling(arg),
                        _ => throw new FormatException($"Unknown function '{ident}'.")
                    };
                }

                return ident switch
                {
                    "pi" => Math.PI,
                    "e" => Math.E,
                    _ => throw new FormatException($"Unknown constant '{ident}'.")
                };
            }

            throw new FormatException("Unexpected character in math expression.");
        }

        private double ParseNumber()
        {
            var start = _pos;
            var seenSeparator = false;
            while (_pos < _text.Length)
            {
                var ch = _text[_pos];
                if (char.IsDigit(ch))
                {
                    _pos++;
                }
                else if ((ch == '.' || ch == ',') && !seenSeparator)
                {
                    seenSeparator = true;
                    _pos++;
                }
                else
                {
                    break;
                }
            }

            var token = _text[start.._pos].Replace(',', '.');
            return double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        }

        private bool Match(char ch)
        {
            if (_pos < _text.Length && _text[_pos] == ch)
            {
                _pos++;
                return true;
            }

            return false;
        }
    }
}
