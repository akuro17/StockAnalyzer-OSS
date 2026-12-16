using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;

namespace StockAnalyzer.Core.Services.Search.Query;

/// <summary>
/// Strict LL(1) parser for querySyntax: "advanced" (phrases, NEAR/N, ONEAR/N, NOT / -term, field:term).
/// Enforces all Phase 2 Section 3.1 limits and error code distinctions (InvalidArgument vs LimitExceeded).
/// </summary>
public static class AstQueryParser
{
    public const int MaxRawLength = 512;
    public const int MaxNormalizedLength = 256;
    public const int MaxWordLength = 64;
    public const int MaxAstNodes = 32;
    public const int MaxLeafTerms = 16;
    public const int MaxProximityGap = 200;

    private enum TokenKind { Word, Phrase, FieldPrefix, KwNot, Minus, OpNear, OpONear }
    private readonly record struct LexToken(TokenKind Kind, string Value, int Number = 0, TickerSearchField? Field = null);

    public static AstQueryParseResult Parse(
        string? rawQuery,
        ImmutableArray<TickerSearchField> allowedFields,
        TickerSearchMatchMode matchMode = TickerSearchMatchMode.All)
    {
        if (rawQuery is null)
        {
            return Fail(TickerSearchQueryValidationError.InvalidArgument, "Query must not be null.");
        }

        if (rawQuery.Length > MaxRawLength)
        {
            return Fail(TickerSearchQueryValidationError.LimitExceeded, $"Raw query exceeds {MaxRawLength} characters.");
        }

        if (matchMode == TickerSearchMatchMode.Any)
        {
            return Fail(TickerSearchQueryValidationError.InvalidArgument, "querySyntax 'advanced' cannot be combined with matchMode 'Any'.");
        }

        string normalized = TickerSearchTextNormalizer.NormalizeText(rawQuery);
        if (normalized.Length > MaxNormalizedLength)
        {
            return Fail(TickerSearchQueryValidationError.InvalidArgument, $"Normalized query exceeds {MaxNormalizedLength} characters.");
        }

        string trimmed = normalized.Trim();
        if (trimmed.Length == 0)
        {
            return Fail(TickerSearchQueryValidationError.InvalidArgument, "Query must not be empty.");
        }

        if (!TryLex(trimmed, out List<LexToken> tokens, out TickerSearchQueryValidationError lexErr, out string? lexMsg))
        {
            return Fail(lexErr, lexMsg!);
        }

        var allowedSet = new HashSet<TickerSearchField>();
        foreach (TickerSearchField f in allowedFields)
        {
            allowedSet.Add(f);
        }

        int pos = 0;
        int totalNodes = 1; // Root AndQueryNode
        int leafCount = 0;
        int positiveClauseCount = 0;
        var clauses = ImmutableArray.CreateBuilder<SearchQueryNode>();
        var positiveTerms = ImmutableArray.CreateBuilder<string>();

        while (pos < tokens.Count)
        {
            LexToken cur = tokens[pos];
            if (cur.Kind == TokenKind.KwNot)
            {
                pos++;
                if (pos >= tokens.Count || tokens[pos].Kind is TokenKind.KwNot or TokenKind.Minus)
                {
                    return Fail(TickerSearchQueryValidationError.InvalidArgument, "Invalid NOT clause or double negation.");
                }

                if (!TryParsePosClause(tokens, ref pos, allowedSet, ref totalNodes, ref leafCount, out SearchQueryNode? inner, out TickerSearchQueryValidationError err, out string? msg))
                {
                    return Fail(err, msg!);
                }

                totalNodes++;
                clauses.Add(new NotQueryNode(inner!));
            }
            else if (cur.Kind == TokenKind.Minus)
            {
                pos++;
                if (!TryParseAtom(tokens, ref pos, allowedSet, ref totalNodes, ref leafCount, out TermQueryNode? atom, out TickerSearchQueryValidationError err, out string? msg))
                {
                    return Fail(err, msg!);
                }

                if (pos < tokens.Count && tokens[pos].Kind is TokenKind.OpNear or TokenKind.OpONear)
                {
                    return Fail(TickerSearchQueryValidationError.InvalidArgument, "Leading '-' binds only to a single term; use 'NOT A NEAR/N B'.");
                }

                totalNodes++;
                clauses.Add(new NotQueryNode(atom!));
            }
            else
            {
                if (!TryParsePosClause(tokens, ref pos, allowedSet, ref totalNodes, ref leafCount, out SearchQueryNode? clause, out TickerSearchQueryValidationError err, out string? msg))
                {
                    return Fail(err, msg!);
                }

                positiveClauseCount++;
                clauses.Add(clause!);
                if (clause is TermQueryNode tn)
                {
                    positiveTerms.Add(tn.Text);
                }
                else if (clause is ProximityQueryNode pn)
                {
                    positiveTerms.Add(pn.Left.Text);
                    positiveTerms.Add(pn.Right.Text);
                }
            }

            if (totalNodes > MaxAstNodes)
            {
                return Fail(TickerSearchQueryValidationError.LimitExceeded, $"AST node count exceeds maximum of {MaxAstNodes}.");
            }

            if (leafCount > MaxLeafTerms)
            {
                return Fail(TickerSearchQueryValidationError.LimitExceeded, $"Leaf term count exceeds maximum of {MaxLeafTerms}.");
            }
        }

        if (positiveClauseCount == 0)
        {
            return Fail(TickerSearchQueryValidationError.InvalidArgument, "Advanced query must contain at least one positive clause.");
        }

        return new AstQueryParseResult(
            true,
            TickerSearchQueryValidationError.None,
            null,
            new AndQueryNode(clauses.ToImmutable()),
            trimmed,
            positiveTerms.ToImmutable());
    }

    private static bool TryParsePosClause(
        List<LexToken> tokens,
        ref int pos,
        HashSet<TickerSearchField> allowedFields,
        ref int totalNodes,
        ref int leafCount,
        out SearchQueryNode? node,
        out TickerSearchQueryValidationError error,
        out string? message)
    {
        if (!TryParseAtom(tokens, ref pos, allowedFields, ref totalNodes, ref leafCount, out TermQueryNode? left, out error, out message))
        {
            node = null;
            return false;
        }

        if (pos < tokens.Count && tokens[pos].Kind is TokenKind.OpNear or TokenKind.OpONear)
        {
            LexToken op = tokens[pos++];
            if (!TryParseAtom(tokens, ref pos, allowedFields, ref totalNodes, ref leafCount, out TermQueryNode? right, out error, out message))
            {
                node = null;
                return false;
            }

            if (pos < tokens.Count && tokens[pos].Kind is TokenKind.OpNear or TokenKind.OpONear)
            {
                node = null;
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = "Chained proximity operators are not supported.";
                return false;
            }

            if (left!.FieldFilter != right!.FieldFilter)
            {
                node = null;
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = "Proximity operands must specify the same field filter (or neither).";
                return false;
            }

            totalNodes++;
            node = new ProximityQueryNode(
                left,
                right,
                op.Kind == TokenKind.OpONear ? ProximityDirection.Ordered : ProximityDirection.Undirected,
                op.Number);
            error = TickerSearchQueryValidationError.None;
            message = null;
            return true;
        }

        node = left;
        return true;
    }

    private static bool TryParseAtom(
        List<LexToken> tokens,
        ref int pos,
        HashSet<TickerSearchField> allowedFields,
        ref int totalNodes,
        ref int leafCount,
        out TermQueryNode? atom,
        out TickerSearchQueryValidationError error,
        out string? message)
    {
        atom = null;
        if (pos >= tokens.Count)
        {
            error = TickerSearchQueryValidationError.InvalidArgument;
            message = "Unexpected end of query.";
            return false;
        }

        TickerSearchField? fieldFilter = null;
        if (tokens[pos].Kind == TokenKind.FieldPrefix)
        {
            fieldFilter = tokens[pos++].Field;
            if (fieldFilter.HasValue && allowedFields.Count > 0 && !allowedFields.Contains(fieldFilter.Value))
            {
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = $"Field '{fieldFilter.Value}' is not in active searchFields.";
                return false;
            }

            if (pos >= tokens.Count)
            {
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = "Field prefix must be followed by a term or phrase.";
                return false;
            }
        }

        LexToken termTok = tokens[pos++];
        if (termTok.Kind is not (TokenKind.Word or TokenKind.Phrase))
        {
            error = TickerSearchQueryValidationError.InvalidArgument;
            message = $"Expected term or phrase, found '{termTok.Value}'.";
            return false;
        }

        string text = termTok.Value;
        if (fieldFilter == TickerSearchField.Hashtags)
        {
            text = text.TrimStart('#');
            if (text.Length == 0)
            {
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = "Hashtags term cannot be '#' alone.";
                return false;
            }
        }

        totalNodes++;
        leafCount++;
        atom = new TermQueryNode(text, termTok.Kind == TokenKind.Phrase, fieldFilter);
        error = TickerSearchQueryValidationError.None;
        message = null;
        return true;
    }

    private static bool TryLex(
        string text,
        out List<LexToken> tokens,
        out TickerSearchQueryValidationError error,
        out string? message)
    {
        tokens = new List<LexToken>();
        error = TickerSearchQueryValidationError.None;
        message = null;
        int i = 0;
        int len = text.Length;

        while (i < len)
        {
            while (i < len && char.IsWhiteSpace(text[i])) i++;
            if (i >= len) break;

            if (text[i] == '-')
            {
                if (i + 1 >= len || char.IsWhiteSpace(text[i + 1]) || text[i + 1] == '-')
                {
                    error = TickerSearchQueryValidationError.InvalidArgument;
                    message = "Invalid standalone '-' or '--' operator.";
                    return false;
                }

                tokens.Add(new LexToken(TokenKind.Minus, "-"));
                i++;
                continue;
            }

            if (text[i] == '"')
            {
                if (!TryReadPhrase(text, ref i, out string phrase, out message))
                {
                    error = TickerSearchQueryValidationError.InvalidArgument;
                    return false;
                }

                tokens.Add(new LexToken(TokenKind.Phrase, phrase));
                continue;
            }

            int start = i;
            int colonIdx = -1;
            while (i < len && !char.IsWhiteSpace(text[i]))
            {
                if (text[i] == ':' && colonIdx < 0)
                {
                    colonIdx = i;
                }

                if (text[i] == '"')
                {
                    if (colonIdx > start && i == colonIdx + 1)
                    {
                        break;
                    }

                    error = TickerSearchQueryValidationError.InvalidArgument;
                    message = "Unexpected quote inside word token.";
                    return false;
                }

                i++;
            }

            if (colonIdx > start)
            {
                string prefix = text.Substring(start, colonIdx - start);
                if (TickerSearchFieldNames.TryParse(prefix, out TickerSearchField field))
                {
                    if (colonIdx + 1 >= len || char.IsWhiteSpace(text[colonIdx + 1]))
                    {
                        error = TickerSearchQueryValidationError.InvalidArgument;
                        message = $"Field prefix '{prefix}:' must be followed by a term.";
                        return false;
                    }

                    tokens.Add(new LexToken(TokenKind.FieldPrefix, prefix, Field: field));
                    i = colonIdx + 1;
                    if (text[i] == '"')
                    {
                        if (!TryReadPhrase(text, ref i, out string phrase, out message))
                        {
                            error = TickerSearchQueryValidationError.InvalidArgument;
                            return false;
                        }

                        tokens.Add(new LexToken(TokenKind.Phrase, phrase));
                    }
                    else
                    {
                        int wStart = i;
                        while (i < len && !char.IsWhiteSpace(text[i]))
                        {
                            if (text[i] == '"')
                            {
                                error = TickerSearchQueryValidationError.InvalidArgument;
                                message = "Unexpected quote inside field term.";
                                return false;
                            }
                            i++;
                        }

                        string word = text.Substring(wStart, i - wStart);
                        if (word.Length > MaxWordLength)
                        {
                            error = TickerSearchQueryValidationError.InvalidArgument;
                            message = $"Word exceeds {MaxWordLength} characters.";
                            return false;
                        }

                        tokens.Add(new LexToken(TokenKind.Word, word));
                    }

                    continue;
                }
            }

            string rawWord = text.Substring(start, i - start);
            if (string.Equals(rawWord, "NOT", StringComparison.Ordinal))
            {
                tokens.Add(new LexToken(TokenKind.KwNot, rawWord));
                continue;
            }

            if (rawWord.StartsWith("NEAR/", StringComparison.Ordinal) || rawWord.StartsWith("ONEAR/", StringComparison.Ordinal))
            {
                bool isOrdered = rawWord[0] == 'O';
                string numPart = rawWord.Substring(isOrdered ? 6 : 5);
                if (!TryParseProximityDistance(numPart, out int dist, out error, out message))
                {
                    return false;
                }

                tokens.Add(new LexToken(isOrdered ? TokenKind.OpONear : TokenKind.OpNear, rawWord, Number: dist));
                continue;
            }

            if (rawWord.Length > MaxWordLength)
            {
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = $"Word exceeds {MaxWordLength} characters.";
                return false;
            }

            tokens.Add(new LexToken(TokenKind.Word, rawWord));
        }

        return true;
    }

    private static bool TryReadPhrase(string text, ref int i, out string phrase, out string? errorMessage)
    {
        phrase = string.Empty;
        errorMessage = null;
        i++; // skip opening quote
        var sb = new StringBuilder();
        bool closed = false;

        while (i < text.Length)
        {
            char c = text[i++];
            if (c == '\\')
            {
                if (i >= text.Length || (text[i] != '"' && text[i] != '\\'))
                {
                    errorMessage = "Invalid escape sequence in phrase.";
                    return false;
                }

                sb.Append(text[i++]);
                continue;
            }

            if (c == '"')
            {
                closed = true;
                break;
            }

            sb.Append(c);
        }

        if (!closed)
        {
            errorMessage = "Unterminated phrase literal.";
            return false;
        }

        if (i < text.Length && !char.IsWhiteSpace(text[i]))
        {
            errorMessage = "Closing quote must be followed by whitespace or end of query.";
            return false;
        }

        phrase = sb.ToString();
        if (string.IsNullOrWhiteSpace(phrase) || phrase.Length > MaxWordLength)
        {
            errorMessage = $"Phrase must be non-empty and at most {MaxWordLength} characters.";
            return false;
        }

        return true;
    }

    private static bool TryParseProximityDistance(
        string numPart,
        out int distance,
        out TickerSearchQueryValidationError error,
        out string? message)
    {
        distance = 0;
        if (numPart.Length == 0)
        {
            error = TickerSearchQueryValidationError.InvalidArgument;
            message = "Proximity distance is missing.";
            return false;
        }

        for (int k = 0; k < numPart.Length; k++)
        {
            if (numPart[k] < '0' || numPart[k] > '9')
            {
                error = TickerSearchQueryValidationError.InvalidArgument;
                message = $"Invalid proximity distance '{numPart}'.";
                return false;
            }
        }

        if (numPart.Length > 1 && numPart[0] == '0')
        {
            error = TickerSearchQueryValidationError.InvalidArgument;
            message = $"Leading zeros are not allowed in proximity distance '{numPart}'.";
            return false;
        }

        if (!int.TryParse(numPart, NumberStyles.None, CultureInfo.InvariantCulture, out distance) || distance > MaxProximityGap)
        {
            error = TickerSearchQueryValidationError.LimitExceeded;
            message = $"Proximity distance '{numPart}' exceeds maximum of {MaxProximityGap}.";
            return false;
        }

        error = TickerSearchQueryValidationError.None;
        message = null;
        return true;
    }

    private static AstQueryParseResult Fail(TickerSearchQueryValidationError err, string msg) =>
        new(false, err, msg, null, string.Empty, ImmutableArray<string>.Empty);
}