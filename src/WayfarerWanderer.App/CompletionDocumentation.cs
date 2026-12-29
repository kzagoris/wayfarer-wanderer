using System.Text.Json;

namespace WayfarerWanderer.App;

/// <summary>What the card beside the completion list says of a suggestion: its signature, from what the server lists of it,
/// over its documentation, both as the hover card shows them (<see cref="QuickDocParser"/>).</summary>
internal static class CompletionDocumentation
{
    /// <summary>The most characters of documentation laid out: a class's longest Javadoc runs to a hundred thousand, which
    /// a card passed by with the arrows has no use for.</summary>
    internal const int MostWords = 16_000;

    private const int MostSignature = 1_000;

    /// <summary>Whether a server is to be asked for the rest of an item: it names one by its data, and holds back its
    /// documentation.</summary>
    public static bool NeedsResolving(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("data", out _) && !item.TryGetProperty("documentation", out _);

    /// <summary>The card of a suggestion from its item as the server resolved it (or a file's own help's words); null where
    /// nothing documents it.</summary>
    public static QuickDoc? Of(CompletionChoice choice, JsonElement item, string language)
    {
        string? words = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("documentation", out JsonElement documentation)
            ? JvmInlayHints.Markdown(documentation)
            : choice.Described is { Length: > 0 } said ? JvmInlayHints.Escaped(said) : null;
        if (string.IsNullOrWhiteSpace(words))
        {
            return null;
        }
        words = Shortened(words);
        (string? owner, string? signature) = Header(choice, item, language);
        if (signature is not { Length: > 0 } || OpensWithItsOwn(words, choice))
        {
            QuickDoc alone = QuickDocParser.Parse(words, language);
            return alone.IsEmpty ? null : alone;
        }
        // Under a fence of its own, so an example the documentation opens with stays in its body.
        QuickDoc doc = QuickDocParser.Parse("```\nsignature\n```\n\n" + words, language);
        return doc.Body.Count == 0 ? null : doc with { Owner = owner, Signature = signature, SignatureLanguage = language };
    }

    /// <summary>Whether the documentation begins with the item's signature itself, in a fence, as a hover's does.</summary>
    private static bool OpensWithItsOwn(string words, CompletionChoice choice)
    {
        if (!words.StartsWith("```", StringComparison.Ordinal))
        {
            return false;
        }
        int close = words.IndexOf("\n```", StringComparison.Ordinal);
        return words[..(close < 0 ? words.Length : close)].Contains(CompletionModel.Bare(choice.Label), StringComparison.Ordinal);
    }

    /// <summary>Documentation no longer than is laid out, cut where a line ends.</summary>
    private static string Shortened(string words)
    {
        if (words.Length <= MostWords)
        {
            return words;
        }
        int line = words.LastIndexOf('\n', MostWords - 1);
        int end = line > MostWords / 2 ? line : char.IsHighSurrogate(words[MostWords - 1]) ? MostWords - 1 : MostWords;
        return words[..end] + "\n\n…";
    }

    /// <summary>What declares the suggestion and its signature. JDT LS says both in the detail
    /// (<c>A.greet(String name) : String</c>, <c>java.util.ArrayList</c>), its type put first as Java writes it; kotlin-lsp
    /// says the parameters and the type beside the label.</summary>
    private static (string? Owner, string? Signature) Header(CompletionChoice choice, JsonElement item, string language)
    {
        const int snippet = 15, package = 9;
        if (choice.Kind == snippet || item.ValueKind != JsonValueKind.Object)
        {
            return default;
        }
        string label = Text(item, "label") ?? choice.Label;
        if (language == "java")
        {
            string detail = Text(item, "detail") is { Length: > 0 } said ? said : label;
            if (detail.Length > MostSignature || choice.Kind == package)
            {
                return (null, Held(detail));
            }
            int type = detail.LastIndexOf(" : ", StringComparison.Ordinal);
            return QuickDocParser.ExtractHeader(type > 0 ? $"{detail[(type + 3)..]} {detail[..type]}" : detail, language);
        }
        if (!item.TryGetProperty("labelDetails", out JsonElement details) || details.ValueKind != JsonValueKind.Object)
        {
            return (null, Held(label));
        }
        string beside = Text(details, "detail") ?? "", described = Text(details, "description") ?? "";
        if (choice.Kind is 7 or 8 or 13 or 22)
        {
            // A type: the package it is of, in parentheses.
            return (beside.Trim(' ', '(', ')') is { Length: > 0 } of ? Held(of) : null, Held(label));
        }
        // A function's parameters, then what it extends and where it is declared: " for Iterable<T> in kotlin.collections".
        int parameters = beside.StartsWith('(') ? ClosingParenthesis(beside) + 1 : 0;
        int declared = beside.LastIndexOf(" in ", StringComparison.Ordinal);
        string? owner = declared >= parameters ? beside[(declared + 4)..].Trim(' ', '(', ')') : null;
        return (owner is { Length: > 0 } ? Held(owner) : null, Held(label + beside[..parameters] + (described.Length > 0 ? ": " + described : "")));
    }

    private static int ClosingParenthesis(string text)
    {
        int depth = 0;
        for (int i = 0; i < text.Length; i++)
        {
            depth += text[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0)
            {
                return i;
            }
        }
        return text.Length - 1;
    }

    private static string Held(string signature) => signature.Length <= MostSignature ? signature : signature[..MostSignature] + "…";

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
