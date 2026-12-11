// From Passenger d97d75a0f src/Passenger.Languages/TextMate/ScopeColours.cs, MIT (notices/Passenger/LICENSE).
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Languages;

/// <summary>Which kind of token each grammar's scopes are; the colour scheme in force colours each kind. A selector
/// names a scope and every scope under it ("string" is "string.quoted.double.json" too), the longest that names a
/// token's innermost scope wins, and a scope no rule names takes its parent's kind. A selector never names a scope's
/// ancestors; language exceptions retain their full scope names from the original colour mapping.</summary>
internal static class ScopeColours
{
    public static readonly IReadOnlyList<(string Selector, TokenKind Kind)> Rules =
    [
        ("comment", TokenKind.Comment),
        ("string", TokenKind.String),
        ("constant.numeric", TokenKind.Number),
        ("constant.language", TokenKind.Keyword),
        ("constant.character.escape", TokenKind.StringEscape),
        ("keyword", TokenKind.Keyword),
        ("keyword.operator", TokenKind.Text),
        ("keyword.operator.new", TokenKind.Keyword),
        ("keyword.operator.expression", TokenKind.Keyword),
        ("storage", TokenKind.Keyword),
        ("variable.language", TokenKind.Keyword),
        ("entity.name.function", TokenKind.Method),
        ("support.function", TokenKind.Method),
        ("entity.name.type", TokenKind.Class),
        ("entity.name.class", TokenKind.Class),
        ("entity.other.inherited-class", TokenKind.Class),
        ("support.class", TokenKind.Class),
        ("support.type.primitive", TokenKind.Keyword),
        ("variable.other.property", TokenKind.Field),
        ("variable.other.object.property", TokenKind.Field),
        ("meta.object-literal.key", TokenKind.Field),
        ("invalid", TokenKind.Text),

        // XML: the whole tag in the tag's colour (its brackets, its =), its attributes' names and values in theirs.
        ("meta.tag", TokenKind.Tag),
        ("entity.name.tag", TokenKind.Tag),
        ("punctuation.definition.tag", TokenKind.Tag),
        ("entity.other.attribute-name", TokenKind.AttributeName),
        ("string.quoted.double.xml", TokenKind.AttributeValue),
        ("string.quoted.single.xml", TokenKind.AttributeValue),
        ("constant.character.entity", TokenKind.Entity),
        ("string.unquoted.cdata", TokenKind.Text),

        // JSON: keys apart from values.
        ("support.type.property-name.json", TokenKind.JsonKey),

        // YAML: keys in their colour, quoted or not; unquoted scalars, anchors and aliases plain; a tag a keyword whole.
        ("entity.name.tag.yaml", TokenKind.YamlKey),
        ("string.unquoted.plain", TokenKind.Text),
        ("string.unquoted.block.yaml", TokenKind.Text),
        ("constant.language.boolean.yaml", TokenKind.Text),
        ("constant.language.null.yaml", TokenKind.Text),
        ("constant.language.value.yaml", TokenKind.Text),
        ("constant.language.merge.yaml", TokenKind.Text),
        ("constant.language.yaml.yaml", TokenKind.Text),
        ("constant.numeric.integer.decimal.yaml", TokenKind.Text),
        ("constant.numeric.integer.binary.yaml", TokenKind.Text),
        ("constant.numeric.integer.octal.yaml", TokenKind.Text),
        ("constant.numeric.integer.hexadecimal.yaml", TokenKind.Text),
        ("constant.numeric.integer.Sexagesimal.yaml", TokenKind.Text),
        ("constant.numeric.float.yaml", TokenKind.Text),
        ("constant.numeric.float.decimal.yaml", TokenKind.Text),
        ("constant.numeric.float.Sexagesimal.yaml", TokenKind.Text),
        ("constant.numeric.float.inf.yaml", TokenKind.Text),
        ("constant.numeric.float.nan.yaml", TokenKind.Text),
        ("constant.numeric.timestamp.yaml", TokenKind.Text),
        ("keyword.control.flow.alias.yaml", TokenKind.Text),
        ("keyword.control.flow.anchor.yaml", TokenKind.Text),
        ("keyword.control.flow.block-scalar.folded.yaml", TokenKind.Text),
        ("keyword.control.flow.block-scalar.literal.yaml", TokenKind.Text),
        ("punctuation.definition.tag.primary.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.secondary.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.named.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.non-specific.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.global.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.private.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.prefix.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.begin.yaml", TokenKind.Keyword),
        ("punctuation.definition.tag.end.yaml", TokenKind.Keyword),

        // Markdown: headings bold in the constant's colour, markers in the keyword's, code in its own.
        ("markup.heading", TokenKind.Heading),
        ("punctuation.definition.heading.markdown", TokenKind.Keyword),
        ("markup.bold", TokenKind.Bold),
        ("punctuation.definition.bold.markdown", TokenKind.Keyword),
        ("markup.italic", TokenKind.Italic),
        ("punctuation.definition.italic.markdown", TokenKind.Keyword),
        ("markup.strikethrough", TokenKind.Text),
        ("markup.inline.raw", TokenKind.Code),
        ("markup.fenced_code", TokenKind.Code),
        ("markup.raw", TokenKind.Code),
        ("meta.separator.markdown", TokenKind.Code),
        ("punctuation.definition.table.markdown", TokenKind.Code),
        ("punctuation.separator.table.markdown", TokenKind.Code),
        ("markup.quote", TokenKind.Quote),
        ("punctuation.definition.quote.begin.markdown", TokenKind.Keyword),
        ("punctuation.definition.list.begin.markdown", TokenKind.Keyword),
        ("string.other.link.title.markdown", TokenKind.Link),
        ("string.other.link.description.markdown", TokenKind.Link),
        ("markup.underline.link", TokenKind.LinkDestination),
        ("constant.other.reference.link.markdown", TokenKind.LinkDestination),
        ("constant.character.escape.markdown", TokenKind.Text),

        // A fenced block in a language with a grammar here is that language from plain text up; another stays code.
        ("meta.embedded.block.json", TokenKind.Text),
        ("meta.embedded.block.jsonc", TokenKind.Text),
        ("meta.embedded.block.jsonl", TokenKind.Text),
        ("meta.embedded.block.shellscript", TokenKind.Text),
        ("meta.embedded.block.xml", TokenKind.Text),
        ("meta.embedded.block.yaml", TokenKind.Text),

        // GraphQL: types as classes, fields and keys as fields, arguments as parameters, a fragment as an operation.
        ("support.type.graphql", TokenKind.Class),
        ("support.type.builtin.graphql", TokenKind.Class),
        ("support.type.enum.graphql", TokenKind.Class),
        ("entity.scalar.graphql", TokenKind.Class),
        ("variable.graphql", TokenKind.Field),
        ("variable.arguments.graphql", TokenKind.Field),
        ("string.unquoted.alias.graphql", TokenKind.Field),
        ("constant.object.key.graphql", TokenKind.Field),
        ("string.unquoted.graphql", TokenKind.Field),
        ("variable.parameter.graphql", TokenKind.Parameter),
        ("constant.character.enum.graphql", TokenKind.EnumMember),
        ("support.type.location.graphql", TokenKind.EnumMember),
        ("entity.name.fragment.graphql", TokenKind.Method),
        ("variable.fragment.graphql", TokenKind.Method),

        // Shell: commands, their arguments and variables plain.
        ("string.unquoted.argument", TokenKind.Text),
        ("string.unquoted.shell", TokenKind.Text),
        ("string.unquoted.pattern", TokenKind.Text),
        ("constant.other.option", TokenKind.Text),
        ("entity.name.command", TokenKind.Text),
        ("entity.name.function.call.shell", TokenKind.Text),
        ("entity.other.attribute-name.shell", TokenKind.Text),
        ("entity.other.attribute-name.bracket.shell", TokenKind.Text),
        ("variable.language.special", TokenKind.Text),
        ("support.function.builtin.shell", TokenKind.Text),
    ];
}
