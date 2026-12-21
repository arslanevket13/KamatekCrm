using System;
using System.Collections.Generic;
using System.Globalization;
using KamatekCrm.Shared.Services;

namespace KamatekCrm.Services.Finance
{
    /// <summary>
    /// Finans giriş stüdyosu için saf, deterministik satır içi para ifadesi hesaplayıcısı.
    /// Türkçe (1.250,50) / invariant (1250.50) sayıları ve (+, -, *, /, parantez) işlemlerini destekler.
    /// </summary>
    // @anchor: finance-inline-money-evaluator
    public static class InlineMoneyExpressionEvaluator
    {
        private const decimal MaxAllowedAmount = 999_999_999.99m;

        public static bool TryEvaluate(string? input, out decimal result)
        {
            result = 0m;
            if (string.IsNullOrWhiteSpace(input))
                return false;

            var normalized = input
                .Replace("₺", string.Empty, StringComparison.Ordinal)
                .Replace("TL", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("TRY", string.Empty, StringComparison.OrdinalIgnoreCase)
                .Replace("×", "*", StringComparison.Ordinal)
                .Replace("÷", "/", StringComparison.Ordinal)
                .Trim();

            if (normalized.Length == 0 || normalized.Length > 128)
                return false;

            if (!TryTokenize(normalized, out var tokens) || tokens.Count == 0)
                return false;

            var parser = new ExpressionParser(tokens);
            if (!parser.TryParseExpression(out var raw) || !parser.IsAtEnd)
                return false;

            if (raw < 0m || raw > MaxAllowedAmount)
                return false;

            result = FinancialCalculator.RoundMoney(raw);
            return result >= 0m && result <= MaxAllowedAmount;
        }

        private enum TokenKind
        {
            Number,
            Plus,
            Minus,
            Star,
            Slash,
            LParen,
            RParen
        }

        private readonly record struct Token(TokenKind Kind, decimal NumberValue = 0m);

        private static bool TryTokenize(string text, out List<Token> tokens)
        {
            tokens = new List<Token>(16);
            int i = 0;

            while (i < text.Length)
            {
                char ch = text[i];

                if (char.IsWhiteSpace(ch))
                {
                    i++;
                    continue;
                }

                if (char.IsDigit(ch) || ch == ',' || ch == '.')
                {
                    int start = i;
                    while (i < text.Length && (char.IsDigit(text[i]) || text[i] == ',' || text[i] == '.'))
                        i++;

                    var slice = text[start..i];
                    if (!TryParseLocalizedNumber(slice, out var num))
                        return false;

                    tokens.Add(new Token(TokenKind.Number, num));
                    continue;
                }

                TokenKind? op = ch switch
                {
                    '+' => TokenKind.Plus,
                    '-' => TokenKind.Minus,
                    '*' => TokenKind.Star,
                    '/' => TokenKind.Slash,
                    '(' => TokenKind.LParen,
                    ')' => TokenKind.RParen,
                    _ => null
                };

                if (op is null)
                    return false;

                tokens.Add(new Token(op.Value));
                i++;
            }

            return true;
        }

        private static bool TryParseLocalizedNumber(string raw, out decimal value)
        {
            value = 0m;
            if (string.IsNullOrEmpty(raw))
                return false;

            int lastComma = raw.LastIndexOf(',');
            int lastDot = raw.LastIndexOf('.');

            string canonical;
            if (lastComma >= 0 && lastDot >= 0)
            {
                // Son ayırıcı ondalık ayırıcıdır (örn. 1.250,50 veya 1,250.50).
                if (lastComma > lastDot)
                    canonical = raw.Replace(".", string.Empty, StringComparison.Ordinal).Replace(',', '.');
                else
                    canonical = raw.Replace(",", string.Empty, StringComparison.Ordinal);
            }
            else if (lastComma >= 0)
            {
                int commaCount = CountChar(raw, ',');
                if (commaCount > 1)
                {
                    // Yalnızca binlik ayırıcı olabilir.
                    canonical = raw.Replace(",", string.Empty, StringComparison.Ordinal);
                }
                else
                {
                    canonical = raw.Replace(',', '.');
                }
            }
            else if (lastDot >= 0)
            {
                int dotCount = CountChar(raw, '.');
                int afterDot = raw.Length - lastDot - 1;
                if (dotCount > 1 || (afterDot == 3 && raw.IndexOf('.') > 0))
                {
                    // Türkçe binlik nokta gösterimi (örn. 1.250 veya 1.250.000).
                    canonical = raw.Replace(".", string.Empty, StringComparison.Ordinal);
                }
                else
                {
                    canonical = raw;
                }
            }
            else
            {
                canonical = raw;
            }

            return decimal.TryParse(
                canonical,
                NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture,
                out value);
        }

        private static int CountChar(string text, char target)
        {
            int count = 0;
            foreach (char c in text)
            {
                if (c == target) count++;
            }
            return count;
        }

        private sealed class ExpressionParser
        {
            private readonly List<Token> _tokens;
            private int _pos;

            public ExpressionParser(List<Token> tokens)
            {
                _tokens = tokens;
            }

            public bool IsAtEnd => _pos >= _tokens.Count;

            public bool TryParseExpression(out decimal value)
            {
                if (!TryParseTerm(out value))
                    return false;

                while (!IsAtEnd && (_tokens[_pos].Kind == TokenKind.Plus || _tokens[_pos].Kind == TokenKind.Minus))
                {
                    var op = _tokens[_pos++].Kind;
                    if (!TryParseTerm(out var rhs))
                        return false;

                    try
                    {
                        value = op == TokenKind.Plus ? value + rhs : value - rhs;
                    }
                    catch (OverflowException)
                    {
                        return false;
                    }
                }

                return true;
            }

            private bool TryParseTerm(out decimal value)
            {
                if (!TryParseFactor(out value))
                    return false;

                while (!IsAtEnd && (_tokens[_pos].Kind == TokenKind.Star || _tokens[_pos].Kind == TokenKind.Slash))
                {
                    var op = _tokens[_pos++].Kind;
                    if (!TryParseFactor(out var rhs))
                        return false;

                    if (op == TokenKind.Slash && rhs == 0m)
                        return false;

                    try
                    {
                        value = op == TokenKind.Star ? value * rhs : value / rhs;
                    }
                    catch (OverflowException)
                    {
                        return false;
                    }
                }

                return true;
            }

            private bool TryParseFactor(out decimal value)
            {
                value = 0m;
                if (IsAtEnd)
                    return false;

                var token = _tokens[_pos++];
                if (token.Kind == TokenKind.Number)
                {
                    value = token.NumberValue;
                    return true;
                }

                if (token.Kind == TokenKind.Plus)
                    return TryParseFactor(out value);

                if (token.Kind == TokenKind.LParen)
                {
                    if (!TryParseExpression(out value))
                        return false;

                    if (IsAtEnd || _tokens[_pos].Kind != TokenKind.RParen)
                        return false;

                    _pos++;
                    return true;
                }

                return false;
            }
        }
    }
}
