using System.Globalization;
using System.Xml;
using Passenger.Core;

namespace WayfarerWanderer.Jvm.Coverage;

/// <summary>Reads JaCoCo's XML report of one module as a stream: a large project's is tens of megabytes.</summary>
internal static class JacocoXmlReader
{
    private sealed class ClassRead(string name)
    {
        public string Name { get; } = name;
        public string? Source { get; set; }
        public CoverageCount Classes, Methods, Lines, Branches;
        public List<CoverageMethod> Members { get; } = [];
    }

    /// <param name="sourceOf">A source's path by its package's folder (<c>example/app</c>) and its name.</param>
    /// <param name="files">Takes each source's lines.</param>
    public static IReadOnlyList<CoveragePackage> Read(Stream xml, Func<string, string, string?> sourceOf,
        IDictionary<string, IReadOnlyList<CoverageLine>> files, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(sourceOf);
        ArgumentNullException.ThrowIfNull(files);
        // It names a DTD, which is neither fetched nor read.
        using XmlReader reader = XmlReader.Create(xml, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null, IgnoreWhitespace = true });
        List<CoveragePackage> packages = [];
        while (reader.Read())
        {
            if (reader.NodeType == XmlNodeType.Element && reader.Name == "package")
            {
                cancel.ThrowIfCancellationRequested();
                packages.Add(ReadPackage(reader, sourceOf, files));
            }
        }
        packages.RemoveAll(package => package.Classes.Count == 0);
        packages.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return packages;
    }

    private static CoveragePackage ReadPackage(XmlReader reader, Func<string, string, string?> sourceOf, IDictionary<string, IReadOnlyList<CoverageLine>> files)
    {
        string folder = reader.GetAttribute("name") ?? string.Empty;
        Dictionary<string, ClassRead> classes = new(StringComparer.Ordinal);
        if (!reader.IsEmptyElement)
        {
            int depth = reader.Depth;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }
                if (reader.Name == "class")
                {
                    ReadClass(reader, folder, classes);
                }
                else if (reader.Name == "sourcefile" && reader.GetAttribute("name") is { } name)
                {
                    IReadOnlyList<CoverageLine> lines = ReadLines(reader);
                    if (lines.Count > 0 && sourceOf(folder, name) is { } path)
                    {
                        files[path] = lines;
                    }
                }
            }
        }
        return new(folder.Replace('/', '.'),
            [.. classes.Values.Where(one => one.Lines.Total > 0).OrderBy(one => one.Name, StringComparer.Ordinal)
                .Select(one => new CoverageClass(one.Name, one.Source is { } source ? sourceOf(folder, source) : null, one.Classes, one.Methods, one.Lines, one.Branches, one.Members))]);
    }

    /// <summary>A class, into the one it is nested in: the name before its first <c>$</c> that is not its own first letter.</summary>
    private static void ReadClass(XmlReader reader, string folder, Dictionary<string, ClassRead> classes)
    {
        string whole = reader.GetAttribute("name") ?? string.Empty;
        string name = folder.Length > 0 && whole.StartsWith(folder + "/", StringComparison.Ordinal) ? whole[(folder.Length + 1)..] : whole;
        int nested = name.IndexOf('$', Math.Min(1, name.Length));
        string outer = nested > 0 ? name[..nested] : name, within = nested > 0 ? name[(nested + 1)..].Replace('$', '.') : string.Empty;
        string? source = reader.GetAttribute("sourcefilename");
        if (!classes.TryGetValue(outer, out ClassRead? into))
        {
            classes[outer] = into = new ClassRead(outer);
        }
        into.Source ??= source;
        if (reader.IsEmptyElement)
        {
            return;
        }
        int depth = reader.Depth;
        while (reader.Read() && reader.Depth > depth)
        {
            if (reader.NodeType != XmlNodeType.Element)
            {
                continue;
            }
            if (reader.Name == "method")
            {
                into.Members.Add(ReadMethod(reader, within));
            }
            else if (reader.Name == "counter")
            {
                CoverageCount count = Count(reader, "covered", "missed");
                switch (reader.GetAttribute("type"))
                {
                    case "LINE": into.Lines += count; break;
                    case "BRANCH": into.Branches += count; break;
                    case "METHOD": into.Methods += count; break;
                    case "CLASS": into.Classes += count; break;
                }
            }
        }
    }

    private static CoverageMethod ReadMethod(XmlReader reader, string within)
    {
        string name = reader.GetAttribute("name") ?? string.Empty, descriptor = reader.GetAttribute("desc") ?? string.Empty;
        int line = Number(reader, "line");
        CoverageCount lines = default, branches = default;
        if (!reader.IsEmptyElement)
        {
            int depth = reader.Depth;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Name == "counter")
                {
                    switch (reader.GetAttribute("type"))
                    {
                        case "LINE": lines = Count(reader, "covered", "missed"); break;
                        case "BRANCH": branches = Count(reader, "covered", "missed"); break;
                    }
                }
            }
        }
        return new(within.Length > 0 ? $"{within}.{name}" : name, descriptor, line, lines, branches);
    }

    private static IReadOnlyList<CoverageLine> ReadLines(XmlReader reader)
    {
        List<CoverageLine> lines = [];
        if (!reader.IsEmptyElement)
        {
            int depth = reader.Depth;
            while (reader.Read() && reader.Depth > depth)
            {
                if (reader.NodeType == XmlNodeType.Element && reader.Name == "line" && Number(reader, "nr") is > 0 and var line)
                {
                    lines.Add(new(line, Count(reader, "ci", "mi"), Count(reader, "cb", "mb")));
                }
            }
        }
        lines.Sort((a, b) => a.Line.CompareTo(b.Line));
        return lines;
    }

    private static CoverageCount Count(XmlReader reader, string covered, string missed) => new(Number(reader, covered), Number(reader, missed));

    private static int Number(XmlReader reader, string attribute) =>
        int.TryParse(reader.GetAttribute(attribute), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : 0;
}
