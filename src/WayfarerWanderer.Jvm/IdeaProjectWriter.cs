using System.Globalization;
using System.Text;
using System.Xml;
using Passenger.Core;

namespace WayfarerWanderer.Jvm;

/// <summary>A project library of an IntelliJ project: its name, the file under <c>.idea/libraries</c> that holds it, its
/// class roots as IntelliJ writes them, and for a repository library its Maven coordinates.</summary>
public sealed record IdeaProjectLibrary(string Name, string File, IReadOnlyList<string> Classes, string? MavenId);

/// <summary>An IntelliJ module's order entry as its <c>.iml</c> lists it: a library, another module or a module library,
/// by name, with its scope (<c>COMPILE</c> where it writes none).</summary>
public sealed record IdeaOrderEntry(string Type, string Name, string Scope);

/// <summary>An IntelliJ project's settings as <c>.idea/misc.xml</c> holds them: its JDK by name, its language level, and
/// the folder its modules compile into.</summary>
public sealed record IdeaProjectSettings(string? JdkName, int? LanguageLevel, string? Output);

/// <summary>
/// Writes IntelliJ's own project files for a project without a build tool, so a project edited in Wayfarer opens the
/// same in IntelliJ: project libraries (<c>.idea/libraries/*.xml</c>, plain or repository), a module's library order
/// entries (<c>*.iml</c>) and the project JDK and language level (<c>.idea/misc.xml</c>). Each write is atomic and keeps
/// the elements, attributes and whitespace it does not change; the file is a build input, so the import runs again.
/// </summary>
public static class IdeaProjectWriter
{
    public static readonly IReadOnlyList<string> Scopes = ["COMPILE", "TEST", "RUNTIME", "PROVIDED"];

    /// <summary>The project's libraries, in file order; with <paramref name="reads"/>, of the files alone that it lets be read, asked of each before it is.</summary>
    public static IReadOnlyList<IdeaProjectLibrary> Libraries(string root, Func<string, bool>? reads = null)
    {
        string folder = Path.Combine(root, ".idea", "libraries");
        List<IdeaProjectLibrary> found = [];
        if (!Directory.Exists(folder))
        {
            return found;
        }
        foreach (string file in Directory.GetFiles(folder, "*.xml").Order(StringComparer.Ordinal))
        {
            if (reads?.Invoke(file) == false || Load(file) is not { } document)
            {
                continue;
            }
            foreach (XmlElement library in document.GetElementsByTagName("library").OfType<XmlElement>())
            {
                List<string> classes = [.. Children(library, "CLASSES").SelectMany(c => Children(c, "root")).Select(r => r.GetAttribute("url")).Where(u => u.Length > 0)];
                string? mavenId = library.GetAttribute("type") == "repository" ? Children(library, "properties").FirstOrDefault()?.GetAttribute("maven-id") : null;
                found.Add(new IdeaProjectLibrary(library.GetAttribute("name"), file, classes, mavenId is { Length: > 0 } ? mavenId : null));
            }
        }
        return found;
    }

    /// <summary>What a repository library takes along as its file lists it: its transitive dependencies (unless
    /// <c>include-transitive-deps="false"</c>), and whether it has source and javadoc roots.</summary>
    public static (bool Transitive, bool Sources, bool Javadoc) MavenLibraryOptions(IdeaProjectLibrary library)
    {
        XmlElement? element = Load(library.File)?.GetElementsByTagName("library").OfType<XmlElement>()
            .FirstOrDefault(candidate => candidate.GetAttribute("name") == library.Name);
        if (element is null)
        {
            return (true, false, false);
        }
        bool transitive = Children(element, "properties").FirstOrDefault()?.GetAttribute("include-transitive-deps") != "false";
        bool Has(string tag) => Children(element, tag).SelectMany(roots => Children(roots, "root")).Any();
        return (transitive, Has("SOURCES"), Has("JAVADOC"));
    }

    /// <summary>The project's settings in <c>.idea/misc.xml</c>: its JDK by name, language level and compiler output
    /// folder (a URL there through <c>$PROJECT_DIR$</c> made a path); each null where the file or attribute is absent.</summary>
    public static IdeaProjectSettings Settings(string root)
    {
        if (Load(Path.Combine(root, ".idea", "misc.xml")) is not { } document
            || document.GetElementsByTagName("component").OfType<XmlElement>().FirstOrDefault(c => c.GetAttribute("name") == "ProjectRootManager") is not { } manager)
        {
            return new IdeaProjectSettings(null, null, null);
        }
        string? jdk = manager.GetAttribute("project-jdk-name") is { Length: > 0 } name ? name : null;
        string? output = Children(manager, "output").FirstOrDefault()?.GetAttribute("url") is { Length: > 0 } url
            ? FolderPath(root, url, "$PROJECT_DIR$")
            : null;
        return new IdeaProjectSettings(jdk, LanguageLevelOf(manager.GetAttribute("languageLevel")), output);
    }

    /// <summary>Reads a language level as IntelliJ writes it (<c>JDK_17</c>, <c>JDK_1_8</c>) as its Java version.</summary>
    private static int? LanguageLevelOf(string text)
    {
        if (!text.StartsWith("JDK_", StringComparison.Ordinal))
        {
            return null;
        }
        string rest = text["JDK_".Length..];
        if (rest.StartsWith("1_", StringComparison.Ordinal))
        {
            rest = rest[2..];
        }
        return int.TryParse(rest, NumberStyles.None, CultureInfo.InvariantCulture, out int level) ? level : null;
    }

    /// <summary>A module's order entries as its <c>.iml</c> lists them: library, module and module library entries with
    /// their scopes; none where the file does not read.</summary>
    public static IReadOnlyList<IdeaOrderEntry> OrderEntries(string iml)
    {
        List<IdeaOrderEntry> found = [];
        if (Load(iml) is not { } document)
        {
            return found;
        }
        foreach (XmlElement entry in document.GetElementsByTagName("orderEntry").OfType<XmlElement>())
        {
            string type = entry.GetAttribute("type");
            string scope = entry.GetAttribute("scope") is { Length: > 0 } s ? s : "COMPILE";
            switch (type)
            {
                case "library":
                    found.Add(new IdeaOrderEntry("library", entry.GetAttribute("name"), scope));
                    break;
                case "module":
                    found.Add(new IdeaOrderEntry("module", entry.GetAttribute("module-name"), scope));
                    break;
                case "module-library":
                    string name = entry.GetElementsByTagName("library").OfType<XmlElement>().FirstOrDefault()?.GetAttribute("name") is { Length: > 0 } n ? n : "(unnamed)";
                    found.Add(new IdeaOrderEntry("module library", name, scope));
                    break;
            }
        }
        return found;
    }

    /// <summary>Writes a repository library for <paramref name="coordinates"/> (<c>group:artifact:version</c>) whose jar
    /// sits in <c>$MAVEN_REPOSITORY$</c>; the import downloads it there when it is missing. With <paramref name="sources"/>
    /// or <paramref name="javadoc"/> its <c>-sources</c> and <c>-javadoc</c> jars are listed as IntelliJ lists them. The libraries there are are
    /// <paramref name="libraries"/>, where the caller read them.</summary>
    public static IdeaProjectLibrary AddMavenLibrary(string root, string coordinates, bool transitive, bool sources = false, bool javadoc = false,
        IReadOnlyList<IdeaProjectLibrary>? libraries = null)
    {
        string[] parts = coordinates.Trim().Split(':');
        if (parts.Length < 3 || parts.Any(part => part.Length == 0))
        {
            throw new ArgumentException($"{coordinates} is not group:artifact:version.", nameof(coordinates));
        }
        (string group, string artifact, string version) = (parts[0], parts[1], parts[^1]);
        string Jar(string suffix) => $"jar://$MAVEN_REPOSITORY$/{group.Replace('.', '/')}/{artifact}/{version}/{artifact}-{version}{suffix}.jar!/";
        string jar = Jar(string.Empty);
        static string Roots(string tag, string? url) => url is null ? $"<{tag} />" : $"<{tag}>\n      <root url=\"{Escape(url)}\" />\n    </{tag}>";
        string name = coordinates.Trim();
        string xml = $"""
            <component name="libraryTable">
              <library name="{Escape(name)}" type="repository">
                <properties {(transitive ? string.Empty : "include-transitive-deps=\"false\" ")}maven-id="{Escape(name)}" />
                <CLASSES>
                  <root url="{Escape(jar)}" />
                </CLASSES>
                {Roots("JAVADOC", javadoc ? Jar("-javadoc") : null)}
                {Roots("SOURCES", sources ? Jar("-sources") : null)}
              </library>
            </component>
            """;
        return WriteLibrary(root, name, xml, [jar], name, libraries);
    }

    /// <summary>Writes a plain library of jars and folders: a jar as a jar root, a folder as a jar directory (its jars).
    /// Paths inside the project are written through <c>$PROJECT_DIR$</c>.</summary>
    public static IdeaProjectLibrary AddJarsLibrary(string root, string name, IReadOnlyList<string> paths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        List<string> classes = [];
        StringBuilder roots = new();
        StringBuilder directories = new();
        foreach (string path in paths)
        {
            string url = Url(root, Path.GetFullPath(path));
            if (Directory.Exists(path))
            {
                classes.Add("file://" + url);
                roots.Append($"      <root url=\"file://{Escape(url)}\" />\n");
                directories.Append($"    <jarDirectory url=\"file://{Escape(url)}\" recursive=\"false\" />\n");
            }
            else
            {
                classes.Add($"jar://{url}!/");
                roots.Append($"      <root url=\"jar://{Escape(url)}!/\" />\n");
            }
        }
        string xml = "<component name=\"libraryTable\">\n"
            + $"  <library name=\"{Escape(name)}\">\n    <CLASSES>\n{roots}    </CLASSES>\n    <JAVADOC />\n    <SOURCES />\n{directories}  </library>\n"
            + "</component>\n";
        return WriteLibrary(root, name, xml, classes, null);
    }

    /// <summary>Removes a project library and every module's entry for it.</summary>
    public static void RemoveLibrary(string root, string name, IEnumerable<string> modules) => RemoveLibrary(Libraries(root), name, modules);

    /// <summary>Removes a library and every module's entry for it: of <paramref name="libraries"/> alone, the files the caller read and may change.</summary>
    public static void RemoveLibrary(IReadOnlyList<IdeaProjectLibrary> libraries, string name, IEnumerable<string> modules)
    {
        foreach (string iml in modules)
        {
            RemoveDependency(iml, name);
        }
        foreach (IdeaProjectLibrary library in libraries.Where(l => l.Name == name))
        {
            File.Delete(library.File);
        }
    }

    /// <summary>Adds a project library to a module's order entries with a scope (COMPILE is written as IntelliJ does,
    /// without one); one already there keeps its place and takes the scope.</summary>
    public static void AddDependency(string iml, string library, string scope = "COMPILE")
    {
        if (!Scopes.Contains(scope))
        {
            throw new ArgumentException($"{scope} is not a scope.", nameof(scope));
        }
        Edit(iml, document =>
        {
            XmlElement manager = Manager(document, iml);
            XmlElement? entry = LibraryEntry(manager, library);
            if (entry is null)
            {
                entry = document.CreateElement("orderEntry");
                entry.SetAttribute("type", "library");
                entry.SetAttribute("name", library);
                entry.SetAttribute("level", "project");
                Append(manager, entry);
            }
            Scope(entry, scope);
        });
    }

    /// <summary>Changes the scope of a module's entry for a library or another module (<paramref name="type"/>
    /// <c>library</c> or <c>module</c>, as <c>OrderEntries</c> lists them), keeping its place.</summary>
    public static void SetDependencyScope(string iml, string type, string name, string scope)
    {
        if (!Scopes.Contains(scope))
        {
            throw new ArgumentException($"{scope} is not a scope.", nameof(scope));
        }
        Edit(iml, document =>
        {
            XmlElement manager = Manager(document, iml);
            XmlElement entry = Children(manager, "orderEntry").FirstOrDefault(e => e.GetAttribute("type") == type
                && e.GetAttribute(type == "module" ? "module-name" : "name") == name)
                ?? throw new ArgumentException($"{Path.GetFileNameWithoutExtension(iml)} has no {type} entry {name}.", nameof(name));
            Scope(entry, scope);
        });
    }

    /// <summary>A module's own JDK by name, or null where it takes the project's (<c>inheritedJdk</c>).</summary>
    public static string? ModuleJdk(string iml) =>
        Load(iml) is { } document
            && document.GetElementsByTagName("orderEntry").OfType<XmlElement>().FirstOrDefault(e => e.GetAttribute("type") == "jdk") is { } entry
            && entry.GetAttribute("jdkName") is { Length: > 0 } name ? name : null;

    /// <summary>Gives a module its own JDK by name, or the project's again when <paramref name="jdkName"/> is null, in the
    /// place its JDK entry holds (else ahead of its other entries), as IntelliJ writes it.</summary>
    public static void SetModuleJdk(string iml, string? jdkName) =>
        Edit(iml, document =>
        {
            XmlElement manager = Manager(document, iml);
            XmlElement entry = document.CreateElement("orderEntry");
            if (jdkName is null)
            {
                entry.SetAttribute("type", "inheritedJdk");
            }
            else
            {
                entry.SetAttribute("type", "jdk");
                entry.SetAttribute("jdkName", jdkName);
                entry.SetAttribute("jdkType", "JavaSDK");
            }
            List<XmlElement> entries = [.. Children(manager, "orderEntry")];
            if (entries.FirstOrDefault(e => e.GetAttribute("type") is "jdk" or "inheritedJdk") is { } old)
            {
                manager.ReplaceChild(entry, old);
            }
            else if (entries.FirstOrDefault() is { } first)
            {
                manager.InsertBefore(entry, first);
                manager.InsertBefore(document.CreateWhitespace(first.PreviousSibling is XmlWhitespace space ? space.Value ?? "\n    " : "\n    "), first);
            }
            else
            {
                Append(manager, entry);
            }
        });

    /// <summary>What a module's folder can be marked as, in IntelliJ's words; Excluded is written as an exclude folder.</summary>
    public static readonly IReadOnlyList<string> FolderKinds = ["Sources", "Tests", "Resources", "Test Resources", "Excluded"];

    /// <summary>A module's marked folders as its .iml lists them: each folder's full path and its kind
    /// (<see cref="FolderKinds"/>), and its excluded folders as <c>Excluded</c>.</summary>
    public static IReadOnlyList<(string Folder, string Kind)> SourceFolders(string iml)
    {
        List<(string, string)> found = [];
        if (Load(iml) is not { } document)
        {
            return found;
        }
        string moduleDir = Path.GetDirectoryName(Path.GetFullPath(iml))!;
        foreach (XmlElement folder in document.GetElementsByTagName("sourceFolder").OfType<XmlElement>())
        {
            string kind = folder.GetAttribute("type") switch
            {
                "java-resource" => "Resources",
                "java-test-resource" => "Test Resources",
                _ => folder.GetAttribute("isTestSource") == "true" ? "Tests" : "Sources",
            };
            found.Add((FolderPath(moduleDir, folder.GetAttribute("url")), kind));
        }
        foreach (XmlElement folder in document.GetElementsByTagName("excludeFolder").OfType<XmlElement>())
        {
            found.Add((FolderPath(moduleDir, folder.GetAttribute("url")), "Excluded"));
        }
        return found;
    }

    /// <summary>Marks a folder of a module as one of <see cref="FolderKinds"/>, or unmarks it when <paramref name="kind"/>
    /// is null; a folder already marked keeps its place and takes the kind. It is written under the module's content root
    /// through <c>$MODULE_DIR$</c>: a source folder, or for Excluded an exclude folder, as IntelliJ writes them.</summary>
    public static void SetSourceFolder(string iml, string folder, string? kind)
    {
        if (kind is not null && !FolderKinds.Contains(kind))
        {
            throw new ArgumentException($"{kind} is not a kind of folder.", nameof(kind));
        }
        string moduleDir = Path.GetDirectoryName(Path.GetFullPath(iml))!;
        string full = Path.GetFullPath(folder);
        if (!PathNames.Within(full, moduleDir))
        {
            throw new ArgumentException($"{full} is outside the module's folder {moduleDir}.", nameof(folder));
        }
        Edit(iml, document =>
        {
            XmlElement manager = Manager(document, iml);
            XmlElement content = Children(manager, "content").FirstOrDefault()
                ?? throw new InvalidDataException($"{iml} has no content root.");
            void Drop(string element)
            {
                foreach (XmlElement gone in Children(content, element).Where(f => PathNames.Same(FolderPath(moduleDir, f.GetAttribute("url")), full)).ToList())
                {
                    if (gone.PreviousSibling is XmlWhitespace space)
                    {
                        content.RemoveChild(space);
                    }
                    content.RemoveChild(gone);
                }
            }
            string relative = Path.GetRelativePath(moduleDir, full).Replace('\\', '/');
            string url = relative == "." ? "file://$MODULE_DIR$" : "file://$MODULE_DIR$/" + relative;
            if (kind != "Excluded")
            {
                Drop("excludeFolder");
            }
            if (kind is null or "Excluded")
            {
                Drop("sourceFolder");
                if (kind is not null && !Children(content, "excludeFolder").Any(f => PathNames.Same(FolderPath(moduleDir, f.GetAttribute("url")), full)))
                {
                    XmlElement excluded = document.CreateElement("excludeFolder");
                    excluded.SetAttribute("url", url);
                    Append(content, excluded);
                }
                return;
            }
            XmlElement? marked = Children(content, "sourceFolder").FirstOrDefault(f => PathNames.Same(FolderPath(moduleDir, f.GetAttribute("url")), full));
            if (marked is null)
            {
                marked = document.CreateElement("sourceFolder");
                marked.SetAttribute("url", url);
                Append(content, marked);
            }
            marked.RemoveAttribute("isTestSource");
            marked.RemoveAttribute("type");
            switch (kind)
            {
                case "Sources":
                    marked.SetAttribute("isTestSource", "false");
                    break;
                case "Tests":
                    marked.SetAttribute("isTestSource", "true");
                    break;
                case "Resources":
                    marked.SetAttribute("type", "java-resource");
                    break;
                default:
                    marked.SetAttribute("type", "java-test-resource");
                    break;
            }
        });
    }

    private static string FolderPath(string moduleDir, string url, string variable = "$MODULE_DIR$")
    {
        string path = url.StartsWith("file://", StringComparison.Ordinal) ? url["file://".Length..] : url;
        path = path.Replace(variable, moduleDir, StringComparison.Ordinal);
        return Path.GetFullPath(path);
    }

    /// <summary>Writes an entry's scope as IntelliJ does: none for COMPILE, else ahead of the name.</summary>
    private static void Scope(XmlElement entry, string scope)
    {
        entry.RemoveAttribute("scope");
        if (scope != "COMPILE")
        {
            XmlAttribute attribute = entry.OwnerDocument.CreateAttribute("scope");
            attribute.Value = scope;
            entry.Attributes.InsertAfter(attribute, entry.Attributes["type"]);
        }
    }

    /// <summary>Removes a library's entry from a module; nothing when it has none.</summary>
    public static void RemoveDependency(string iml, string library) =>
        Edit(iml, document =>
        {
            XmlElement manager = Manager(document, iml);
            if (LibraryEntry(manager, library) is { } entry)
            {
                if (entry.PreviousSibling is XmlWhitespace space)
                {
                    manager.RemoveChild(space);
                }
                manager.RemoveChild(entry);
            }
        });

    /// <summary>Sets the project JDK by its name in the table, and the language level (<c>JDK_17</c>) when given.</summary>
    public static void SetProjectJdk(string root, string jdkName, int? languageLevel = null) =>
        Edit(Path.Combine(root, ".idea", "misc.xml"), document =>
        {
            XmlElement manager = document.GetElementsByTagName("component").OfType<XmlElement>().FirstOrDefault(c => c.GetAttribute("name") == "ProjectRootManager")
                ?? throw new InvalidDataException(".idea/misc.xml has no ProjectRootManager.");
            manager.SetAttribute("project-jdk-name", jdkName);
            manager.SetAttribute("project-jdk-type", "JavaSDK");
            if (languageLevel is int level)
            {
                manager.SetAttribute("languageLevel", level <= 8 ? $"JDK_1_{level}" : $"JDK_{level}");
            }
        });

    /// <summary>Sets the project's compiler output folder (<c>$PROJECT_DIR$/out</c> for a folder inside the project).</summary>
    public static void SetOutput(string root, string folder) =>
        Edit(Path.Combine(root, ".idea", "misc.xml"), document =>
        {
            XmlElement manager = document.GetElementsByTagName("component").OfType<XmlElement>().FirstOrDefault(c => c.GetAttribute("name") == "ProjectRootManager")
                ?? throw new InvalidDataException(".idea/misc.xml has no ProjectRootManager.");
            XmlElement output = Children(manager, "output").FirstOrDefault() ?? (XmlElement)manager.AppendChild(document.CreateElement("output"))!;
            output.SetAttribute("url", "file://" + Url(root, Path.GetFullPath(folder)));
        });

    /// <summary>A path as IntelliJ writes it in a project file: through <c>$PROJECT_DIR$</c> inside the project, with
    /// forward slashes.</summary>
    public static string Url(string root, string path)
    {
        string full = Path.GetFullPath(path);
        string written = PathNames.Within(full, Path.GetFullPath(root))
            ? "$PROJECT_DIR$/" + Path.GetRelativePath(root, full)
            : full;
        return written.Replace('\\', '/').TrimEnd('/');
    }

    private static IdeaProjectLibrary WriteLibrary(string root, string name, string xml, IReadOnlyList<string> classes, string? mavenId, IReadOnlyList<IdeaProjectLibrary>? libraries = null)
    {
        if ((libraries ?? Libraries(root)).Any(library => library.Name == name))
        {
            throw new ArgumentException($"The project already has a library named {name}.", nameof(name));
        }
        string folder = Directory.CreateDirectory(Path.Combine(root, ".idea", "libraries")).FullName;
        string stem = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_'));
        string file = Path.Combine(folder, stem + ".xml");
        for (int n = 2; File.Exists(file); n++)
        {
            file = Path.Combine(folder, $"{stem}_{n}.xml");
        }
        AtomicFile.Write(file, Encoding.UTF8.GetBytes(xml.Replace("\r\n", "\n", StringComparison.Ordinal)));
        return new IdeaProjectLibrary(name, file, classes, mavenId);
    }

    private static XmlElement Manager(XmlDocument document, string iml) =>
        document.GetElementsByTagName("component").OfType<XmlElement>().FirstOrDefault(c => c.GetAttribute("name") == "NewModuleRootManager")
            ?? throw new InvalidDataException($"{iml} has no module roots.");

    private static XmlElement? LibraryEntry(XmlElement manager, string library) =>
        Children(manager, "orderEntry").FirstOrDefault(e => e.GetAttribute("type") == "library" && e.GetAttribute("name") == library);

    /// <summary>Appends an element after the parent's last child element, in that element's indentation.</summary>
    private static void Append(XmlElement parent, XmlElement element)
    {
        XmlNode? last = parent.ChildNodes.OfType<XmlElement>().LastOrDefault();
        string indent = last?.PreviousSibling is XmlWhitespace space ? space.Value ?? "\n    " : "\n    ";
        XmlNode after = last ?? (XmlNode)parent;
        if (last is null)
        {
            parent.AppendChild(parent.OwnerDocument.CreateWhitespace(indent));
            parent.AppendChild(element);
            return;
        }
        parent.InsertAfter(element, after);
        parent.InsertAfter(parent.OwnerDocument.CreateWhitespace(indent), after);
    }

    private static void Edit(string file, Action<XmlDocument> change)
    {
        XmlDocument document = Load(file) ?? throw new InvalidDataException($"{file} is not an IntelliJ project file.");
        change(document);
        bool declared = document.FirstChild is XmlDeclaration;
        using MemoryStream bytes = new();
        using (XmlWriter writer = XmlWriter.Create(bytes, new XmlWriterSettings { Encoding = new UTF8Encoding(false), OmitXmlDeclaration = !declared, Indent = false, NewLineHandling = NewLineHandling.None }))
        {
            document.Save(writer);
        }
        AtomicFile.Write(file, bytes.ToArray());
    }

    private static XmlDocument? Load(string file)
    {
        if (!File.Exists(file))
        {
            return null;
        }
        XmlDocument document = new() { XmlResolver = null, PreserveWhitespace = true };
        try
        {
            using XmlReader reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            document.Load(reader);
            return document;
        }
        catch (Exception unreadable) when (unreadable is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static IEnumerable<XmlElement> Children(XmlElement parent, string name) =>
        parent.ChildNodes.OfType<XmlElement>().Where(e => e.Name == name);

    private static string Escape(string text) => System.Security.SecurityElement.Escape(text) ?? text;
}
