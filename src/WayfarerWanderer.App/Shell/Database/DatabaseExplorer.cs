// From Passenger 32c967849 src/Passenger.App/Database/DatabaseExplorer.cs, MIT (notices/Passenger/LICENSE): English
// literals in place of Words; a found connection's kind said before where it was found.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using WayfarerWanderer.App.Shell.ToolWindows;
using Passenger.Core;
using Passenger.Editor;

namespace WayfarerWanderer.App.Shell.Database;

public enum DatabaseNodeKind
{
    Connection,
    Database,
    Schema,
    Group,
    Table,
    View,
    Routine,
    Column,
    Key,
    Index,
    Trigger,
    Note,
}

/// <summary>A row of the explorer: a connection, a database, a schema, a group of a schema's tables, views or routines or
/// of a table's columns, keys, indexes, triggers or partitions, one of those, or a note (none, or why a read failed). What
/// is under it is read as it is first opened.</summary>
public sealed class DatabaseNode(DatabaseNodeKind kind, string title, int depth, DatabaseSource source) : Observable, ITreeRow
{
    private bool expanded;
    private DatabaseMark mark = source.Mark;

    public DatabaseNodeKind Kind { get; } = kind;
    public string Title { get; } = title;
    public int Depth { get; } = depth;
    /// <summary>The connection it reads through, its mark as the connection's stands (<see cref="DatabaseExplorer"/>).</summary>
    public DatabaseSource Source { get; internal set; } = source;

    /// <summary>The database it stands in, its schema and its table or view, as far as it has them.</summary>
    public string Database { get; init; } = string.Empty;
    public string Schema { get; init; } = string.Empty;
    public string Object { get; init; } = string.Empty;

    /// <summary>string its row shows in place of its title, in the person's language: a group's or a note's, whose title
    /// is their English.</summary>
    public string? Said { get; init; }

    /// <summary>string shown muted after its title: a column's type, a routine's kind, where a connection was found and its engine.</summary>
    public string Detail { get => detail; set => Set(ref detail, value); }

    private string detail = string.Empty;

    /// <summary>A column's, index's or trigger's own name, and a column's type.</summary>
    public string Member { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;

    /// <summary>A partitioned table's partitions, listed under it as it opens; null for any other row.</summary>
    public IReadOnlyList<DatabaseObject>? Partitions { get; init; }

    public List<DatabaseNode>? Children { get; set; }

    /// <summary>Whether it opens to rows under it: a Redis key opens its value among the editors instead.</summary>
    public bool Expands => Kind is not (DatabaseNodeKind.Column or DatabaseNodeKind.Key or DatabaseNodeKind.Index or DatabaseNodeKind.Routine or DatabaseNodeKind.Trigger
        or DatabaseNodeKind.Note) && !(Kind == DatabaseNodeKind.Table && Source.Engine.HoldsKeys);
    public bool IsExpanded { get => expanded; set => Set(ref expanded, value); }

    /// <summary>A connection's mark as it stands, which its row shows.</summary>
    public DatabaseMark Mark { get => mark; set => Set(ref mark, value); }

    /// <summary>Why a connection waits before it opens (the folder not trusted yet), which its row shows greyed, its tip saying
    /// so; null where it may open.</summary>
    public string? Waits { get => waits; set => Set(ref waits, value); }

    private string? waits;

    /// <summary>The table or view it names, for a table's or view's row.</summary>
    public DatabaseTable? Table => Kind is DatabaseNodeKind.Table or DatabaseNodeKind.View ? new DatabaseTable(Schema, Object) : null;

    /// <summary>The object its row names, whose definition it shows and whose scripts it makes; null for a connection, a
    /// database, a schema, a group, a key or a note.</summary>
    public DatabaseObjectRef? Target => Kind switch
    {
        DatabaseNodeKind.Table => new DatabaseObjectRef(DatabaseObjectKind.Table, Schema, Object),
        DatabaseNodeKind.View => new DatabaseObjectRef(DatabaseObjectKind.View, Schema, Object, Detail: Detail),
        DatabaseNodeKind.Routine => new DatabaseObjectRef(DatabaseObjectKind.Routine, Schema, Object, Detail: Detail),
        DatabaseNodeKind.Trigger => new DatabaseObjectRef(DatabaseObjectKind.Trigger, Schema, Member, Object),
        DatabaseNodeKind.Index => new DatabaseObjectRef(DatabaseObjectKind.Index, Schema, Member, Object),
        DatabaseNodeKind.Column => new DatabaseObjectRef(DatabaseObjectKind.Column, Schema, Member, Object, Type),
        _ => null,
    };

    public string IconKey => Kind switch
    {
        DatabaseNodeKind.Connection or DatabaseNodeKind.Database => IconKeys.Database,
        DatabaseNodeKind.Schema => IconKeys.DatabaseSchema,
        DatabaseNodeKind.Group => IconKeys.SolutionFolder,
        DatabaseNodeKind.Table => IconKeys.DatabaseTable,
        DatabaseNodeKind.View => IconKeys.DatabaseView,
        DatabaseNodeKind.Routine => IconKeys.DatabaseRoutine,
        DatabaseNodeKind.Column => IconKeys.DatabaseColumn,
        DatabaseNodeKind.Key => IconKeys.DatabaseKey,
        DatabaseNodeKind.Index => IconKeys.DatabaseIndex,
        DatabaseNodeKind.Trigger => IconKeys.DatabaseTrigger,
        _ => IconKeys.Info,
    };
}

/// <summary>DB Deck: every connection, found or made by hand, as a tree read as it is opened, down to each
/// table's columns, keys and indexes; a table or view opens its data among the editors, and a connection a console.
/// Typing in the tree, or in its filter, narrows the rows read so far to those whose names hold the words.</summary>
public sealed class DatabaseExplorer : DockPanel
{
    private readonly DatabaseController controller;
    private readonly Func<DatabaseSource, string?> refused;
    private readonly Func<DatabaseSource, string?> waits;
    private readonly TextBox search = SearchBox.Finding("Filter database objects");
    private readonly TreeList list = new() { Name = "DatabaseTree", Classes = { StyleClasses.Tree } };
    private readonly TreeRows<DatabaseNode> rows = [];
    private readonly EmptyState empty = new();
    private readonly Banner signingIn = new() { Name = "DatabaseSignInCode" };
    private readonly CopyButton copyCode;
    private readonly Button stop;
    private readonly Func<string, MenuItem> item;
    private readonly Func<string, string?> whyNot;
    private List<DatabaseNode> roots = [];

    /// <param name="refused">Why a connection may not be opened, or null where it may.</param>
    /// <param name="waits">Why a connection waits whoever asks (<see cref="DatabaseNode.Waits"/>), or null where it does not.</param>
    /// <param name="item">A row menu's item for one of the window's actions, as it runs on the chosen row.</param>
    /// <param name="whyNot">Why one of the window's actions cannot run on the chosen row now, or null where it can.</param>
    public DatabaseExplorer(DatabaseController controller, Func<DatabaseSource, string?> refused, Func<DatabaseSource, string?> waits, Func<string, MenuItem> item,
        Func<string, string?> whyNot)
    {
        this.controller = controller;
        this.refused = refused;
        this.waits = waits;
        this.item = item;
        this.whyNot = whyNot;
        search.Name = "DatabaseSearch";
        stop = ToolButtons.Of(AppActions.DatabaseCancel, IconKeys.Stop, "Stop Database Operation", Request);
        // After the tip's own words are said again as it is shown, so its why stays.
        stop.AttachedToVisualTree += (_, _) => GreyStop();
        Border side = ToolBars.Side(
            ToolButtons.Of(AppActions.DatabaseAdd, IconKeys.Add, "New Database Connection…", Request),
            ToolButtons.Of(AppActions.DatabaseRefresh, IconKeys.Rerun, "Refresh Database Connections", Request),
            ToolButtons.Of(AppActions.DatabaseConsole, IconKeys.SqlConsole, "Open Query Console", Request),
            ToolButtons.Of(AppActions.DatabaseOpenTable, IconKeys.DatabaseTable, "Open Table Data", Request),
            ToolBars.Gap(),
            stop);
        Border top = ToolBars.Filter(search);
        copyCode = signingIn.Copy("Copy Code");
        Children.Add(side);
        Children.Add(top);
        Children.Add(signingIn);
        sharedProblem.Link("Close", controller.CloseSharedProblem);
        Children.Add(sharedProblem);
        markGone = new MarkNotice(controller, "DatabaseMarkGone");
        Children.Add(markGone.Banner);
        Children.Add(new Panel { Children = { list, empty } });
        empty.ActionRequested += (_, action) => Request(action);
        list.ItemsSource = rows;
        ReusedRows.Use(list, Row);
        TreeKeys.Attach<DatabaseNode>(list, node => IdeErrors.Observe(ToggleAsync(node)), node =>
        {
            if (node.Table is not null)
            {
                Request(AppActions.DatabaseOpenTable);
                return true;
            }
            if (node.Target is not null && !node.Expands)
            {
                Request(AppActions.DatabaseShowDdl);
                return true;
            }
            return false;
        }, new ListActs
        {
            // A connection's own, as its menu shows them: never a table's or a column's, which F2 and Delete leave be.
            Edit = () => OnConnection(AppActions.DatabaseConnectionEdit),
            Remove = () => OnConnection(AppActions.DatabaseConnectionRemove),
        });
        ListMenus.Attach(list, Menu);
        TypedText.Hear(search, Filter);
        ListFilter.Over(search, list);
        controller.Changed += (_, _) => Show();
        Show();
    }

    /// <summary>What is wrong in the project's shared connections, and a mark they took off.</summary>
    private readonly Banner sharedProblem = NamedProblem();
    private readonly MarkNotice markGone;

    private static Banner NamedProblem()
    {
        Banner banner = Banner.Wrapping();
        banner.Name = "DatabaseSharedProblem";
        return banner;
    }

    /// <summary>An action asked of the window by a button, a menu or the keys.</summary>
    public event EventHandler<string>? ActionRequested;

    /// <summary>The row chosen, whose connection, table or view the window's actions act on.</summary>
    public DatabaseNode? Chosen => list.SelectedItem as DatabaseNode;

    /// <summary>The rows shown, for a test or an agent to find a row by.</summary>
    public IReadOnlyList<DatabaseNode> Rows => rows;

    private void Request(string action) => ActionRequested?.Invoke(this, action);

    private void OnConnection(string action)
    {
        if (Chosen is { Kind: DatabaseNodeKind.Connection })
        {
            Request(action);
        }
    }

    /// <summary>Stop greyed with why while nothing runs for it to end, as its action is: an import and an export too.</summary>
    public void GreyStop() => ToolButtons.Grey(stop, whyNot(AppActions.DatabaseCancel), ActionTips.Of(stop));

    /// <summary>Shows what a sign-in in the browser asks of the person over the tree, with its code to copy, while it waits
    /// for them; null takes it away.</summary>
    public void SayCode(string? asked, string? code)
    {
        signingIn.Say(asked);
        copyCode.Text = code;
    }

    /// <summary>The folder's trust changed: each connection's row greyed, or no longer, as it now waits.</summary>
    public void FollowTrust() => Show();

    /// <summary>Chooses a row.</summary>
    public void Choose(DatabaseNode node)
    {
        list.SelectedItem = node;
        list.ScrollIntoView(node);
    }

    /// <summary>Opens or closes a row, reading what is under it as it first opens; a connection opens only as the person asks.</summary>
    public async Task ToggleAsync(DatabaseNode node)
    {
        if (!node.Expands)
        {
            return;
        }
        if (controller.Busy)
        {
            controller.Refuse(Refusals.DatabaseBusy);
            return;
        }
        list.SelectedItem = node;
        if (!node.IsExpanded && node.Kind == DatabaseNodeKind.Connection && refused(node.Source) is { } why)
        {
            controller.Refuse(why);
            return;
        }
        if (node.IsExpanded)
        {
            node.IsExpanded = false;
            Left(node);
            rows.Close(node);
            return;
        }
        if (node.Children is null && await ReadUnderAsync(node) is { } children)
        {
            node.Children = children;
        }
        if (node.Children is null || !rows.Contains(node))
        {
            return;
        }
        node.IsExpanded = true;
        Left(node);
        rows.Open(node, TreeRows<DatabaseNode>.Shown(node.Children, n => n.Children));
    }

    /// <summary>While the filter holds words, each row it showed, by whether the person has it open: the filter opens those it finds something under.</summary>
    private readonly Dictionary<DatabaseNode, bool> left = [];

    /// <summary>Keeps a row opened or closed under the filter so once it is cleared.</summary>
    private void Left(DatabaseNode node)
    {
        if (left.ContainsKey(node))
        {
            left[node] = node.IsExpanded;
        }
    }

    /// <summary>Reads again what is under a connection, forgetting what was read.</summary>
    public void Forget(DatabaseSource source)
    {
        if (roots.FirstOrDefault(r => r.Source.Id == source.Id) is { } root)
        {
            if (root.IsExpanded)
            {
                root.IsExpanded = false;
                rows.Close(root);
            }
            root.Children = null;
        }
    }

    /// <summary>Reads again what a connection's database holds where the tree read it (a table made in it since): its row
    /// closed, forgotten and opened again with the rows under it that were open; one not read yet is left to be read as it opens.</summary>
    public async Task ReadAgainAsync(DatabaseSource source, string database)
    {
        if (Find(roots) is { } found)
        {
            await ReadAgainAsync(found);
        }

        DatabaseNode? Find(IEnumerable<DatabaseNode> nodes)
        {
            foreach (DatabaseNode node in nodes)
            {
                if (node.Source.Id == source.Id && (node.Kind == DatabaseNodeKind.Database && node.Database == database
                    || node.Kind == DatabaseNodeKind.Connection && node.Source.Engine.IsFile))
                {
                    return node;
                }
                if (Find(node.Children ?? []) is { } under)
                {
                    return under;
                }
            }
            return null;
        }
    }

    /// <summary>Reads again what every connection opened before holds, its open rows open again and the chosen one chosen; one not
    /// opened yet stays so, and one closed since is read as it opens again.</summary>
    public async Task ReadAgainAsync()
    {
        string? chosen = Chosen is { } node ? Key(node) : null;
        Guid? of = Chosen?.Source.Id;
        foreach (DatabaseNode root in roots.Where(r => r.Children is not null).ToList())
        {
            await ReadAgainAsync(root);
        }
        if (chosen is not null && rows.FirstOrDefault(r => r.Source.Id == of && Key(r) == chosen) is { } again)
        {
            list.SelectedItem = again;
        }
    }

    private async Task ReadAgainAsync(DatabaseNode found)
    {
        if (found.Children is null)
        {
            return;
        }
        HashSet<string> open = [];
        Opened(found.Children);
        bool shown = found.IsExpanded;
        if (shown)
        {
            found.IsExpanded = false;
            rows.Close(found);
        }
        found.Children = null;
        if (!shown)
        {
            return;
        }
        await ToggleAsync(found);
        await OpenAgainAsync(found.Children ?? []);

        void Opened(IEnumerable<DatabaseNode> nodes)
        {
            foreach (DatabaseNode node in nodes.Where(n => n.IsExpanded))
            {
                open.Add(Key(node));
                Opened(node.Children ?? []);
            }
        }

        async Task OpenAgainAsync(IReadOnlyList<DatabaseNode> nodes)
        {
            foreach (DatabaseNode node in nodes.Where(n => n.Expands && !n.IsExpanded && open.Contains(Key(n))).ToList())
            {
                await ToggleAsync(node);
                await OpenAgainAsync(node.Children ?? []);
            }
        }
    }

    /// <summary>What a row is among its connection's, whichever read made it.</summary>
    private static string Key(DatabaseNode node) => $"{node.Kind}|{node.Database}|{node.Schema}|{node.Object}|{node.Title}";

    private async Task<List<DatabaseNode>?> ReadUnderAsync(DatabaseNode node)
    {
        DatabaseSource source = node.Source;
        int depth = node.Depth + 1;
        switch (node.Kind)
        {
            case DatabaseNodeKind.Connection when source.Engine.IsFile:
                return await ObjectsAsync(node, source.Database, depth);
            case DatabaseNodeKind.Connection:
                IReadOnlyList<string>? databases = await controller.ReadAsync(source, $"Opening {source.Named}…", cancel => DatabaseClient.DatabasesAsync(source, cancel));
                return databases is null ? null : Notes(depth, [.. databases.OrderBy(d => d != source.Database).Select(d =>
                    new DatabaseNode(DatabaseNodeKind.Database, d, depth, source) { Database = d, Detail = d == source.Database ? "default" : string.Empty })],
                    "No databases", source);
            case DatabaseNodeKind.Database:
                return await ObjectsAsync(node, node.Database, depth);
            case DatabaseNodeKind.Table or DatabaseNodeKind.View:
                DatabaseSource within = source.In(node.Database);
                DatabaseTable table = node.Table!;
                DatabaseSchema? schema = await controller.ReadAsync(source, $"Reading {table.ToString()}…", cancel => DatabaseClient.SchemaAsync(within, table, cancel));
                if (schema is null)
                {
                    return null;
                }
                List<DatabaseNode> parts =
                [
                    Group(source.Engine.ColumnsGroup, depth, node,
                        [.. schema.Columns.Select(c => Part(DatabaseNodeKind.Column, c.Name, c.Name,
                            DatabaseText.ColumnDetail(c.Type, c.Nullable ? "yes" : "no", c.Primary ? "yes" : "no", c.Generated ? "yes" : "no"), c.Type))]),
                ];
                if (node.Kind == DatabaseNodeKind.Table)
                {
                    parts.Add(Group(("Keys", "No keys"), depth, node,
                        [.. schema.Keys.Select((k, at) => Part(DatabaseNodeKind.Key, k, string.Empty, said: schema.KeysSaid?[at]))]));
                    parts.Add(Group(("Indexes", "No indexes"), depth, node, [.. schema.Indexes.DistinctBy(i => i.Said).Select(i => Part(DatabaseNodeKind.Index, i.Said, i.Name))]));
                }
                if (node.Kind == DatabaseNodeKind.Table && source.Engine.SpeaksSql || schema.Triggers.Count > 0)
                {
                    parts.Add(Group(("Triggers", "No triggers"), depth, node, [.. schema.Triggers.Select(t => Part(DatabaseNodeKind.Trigger, t.Name, t.Name, t.Said))]));
                }
                if (node.Partitions is { } partitions)
                {
                    // Last, as there may be thousands; each a table, named with its schema where that is not its table's.
                    parts.Add(Group(("Partitions", "No partitions"), depth, node, [.. partitions.Select(p =>
                        new DatabaseNode(DatabaseNodeKind.Table, p.Schema == node.Schema ? p.Name : $"{p.Schema}.{p.Name}", depth + 1, source)
                        {
                            Database = node.Database, Schema = p.Schema, Object = p.Name, Detail = p.Detail, Partitions = p.Partitions,
                        })]));
                }
                return parts;

                DatabaseNode Part(DatabaseNodeKind kind, string title, string member, string? detail = null, string type = "", string? said = null) => new(kind, title, depth + 1, source)
                {
                    Database = node.Database, Schema = node.Schema, Object = node.Object, Member = member, Detail = detail ?? string.Empty, Type = type,
                    Said = said,
                };
            default:
                return node.Children ?? [];
        }
    }

    /// <summary>A database's schemas, each with its tables, views and routines grouped; SQLite's and MySQL's one schema is left
    /// out, its groups standing under the database itself.</summary>
    private async Task<List<DatabaseNode>?> ObjectsAsync(DatabaseNode node, string database, int depth)
    {
        DatabaseSource source = node.Source;
        IReadOnlyList<(string Schema, IReadOnlyList<DatabaseObject> Objects)>? read = await controller.ReadAsync(source, $"Reading {database}…",
            cancel => DatabaseClient.ObjectsAsync(source.In(database), cancel));
        if (read is null)
        {
            return null;
        }
        if (source.Engine.HoldsKeys)
        {
            // A Redis database's keys stand under their types, each with its time to live.
            return Notes(depth, [.. read.Where(t => t.Objects.Count > 0).Select(t => Group((RedisClient.GroupSaid(t.Schema), "No keys"), depth, node, [.. t.Objects.Select(k =>
                new DatabaseNode(DatabaseNodeKind.Table, k.Name, depth + 1, source) { Database = database, Object = k.Name, Detail = k.DetailSaid ?? k.Detail })])),
                .. read.Where(t => t.Schema == RedisClient.KeysUnlisted).Select(t => new DatabaseNode(DatabaseNodeKind.Note, t.Schema, depth, source)
                {
                    Said = $"Only the first {Numbers.Said(RedisClient.MostKeys)} keys are listed: SCAN in a console reads the rest",
                })], "No keys", source);
        }
        bool flat = !source.Engine.NamesSchemas || source.Engine.SchemaIsDatabase;
        List<DatabaseNode> shown = [];
        foreach ((string schema, IReadOnlyList<DatabaseObject> objects) in read)
        {
            int level = flat ? depth : depth + 1;
            List<DatabaseNode> groups = [];
            (string, string) tables = source.Engine.TablesGroup;
            foreach ((DatabaseObjectKind kind, (string, string) title) in new[] { (DatabaseObjectKind.Table, tables), (DatabaseObjectKind.View, ("Views", "No views")),
                (DatabaseObjectKind.Routine, ("Routines", "No routines")), (DatabaseObjectKind.File, ("Files", "No files")) })
            {
                // A folder's file reads as a view does.
                List<DatabaseNode> members = [.. objects.Where(o => o.Kind == kind).Select(o => new DatabaseNode(kind switch
                {
                    DatabaseObjectKind.Table => DatabaseNodeKind.Table,
                    DatabaseObjectKind.View or DatabaseObjectKind.File => DatabaseNodeKind.View,
                    _ => DatabaseNodeKind.Routine,
                }, o.Name, level + 1, source) { Database = database, Schema = o.Schema, Object = o.Name, Detail = o.Detail, Partitions = o.Partitions })];
                if (members.Count > 0 || kind == DatabaseObjectKind.Table && objects.Any(o => o.Kind != DatabaseObjectKind.File))
                {
                    groups.Add(Group(title, level, node, members));
                }
            }
            if (flat)
            {
                shown.AddRange(groups);
            }
            else
            {
                shown.Add(new DatabaseNode(DatabaseNodeKind.Schema, schema, depth, source)
                {
                    Said = source.Engine.ReadsFolderFiles && schema == DuckDbFiles.Schema ? "Folder files" : null, Database = database, Schema = schema,
                    Children = groups,
                });
            }
        }
        return Notes(depth, shown, "No schemas", source);
    }

    /// <summary>A group's row, titled by the first of <paramref name="named"/>, a note of the second under it where it holds none.</summary>
    private static DatabaseNode Group((string Title, string None) named, int depth, DatabaseNode under, List<DatabaseNode> members) =>
        new(DatabaseNodeKind.Group, named.Title, depth, under.Source)
        {
            Said = named.Title, Database = under.Database, Schema = under.Schema, Object = under.Object, Detail = Numbers.Said(members.Count, 0),
            Children = Notes(depth + 1, members, named.None, under.Source),
        };

    /// <summary>The rows of a level, or a note saying it has none.</summary>
    private static List<DatabaseNode> Notes(int depth, List<DatabaseNode> members, string none, DatabaseSource source) =>
        members.Count > 0 ? members : [new DatabaseNode(DatabaseNodeKind.Note, none, depth, source) { Said = none }];

    /// <summary>The chosen row's menu, each item its action's (<see cref="item"/>): titled, keyed and greyed with why as the
    /// window's menus have it, the list's own key beside what Enter, F2 and Delete do on the row.</summary>
    private IReadOnlyList<Control> Menu()
    {
        if (Chosen is not { } node)
        {
            return [];
        }
        List<Control> items = [];
        if (node.Table is not null)
        {
            items.Add(ListMenus.OnKey(item(AppActions.DatabaseOpenTable), ListKeys.OpenKey));
            if (node.Source.Engine.HoldsKeys)
            {
                items.Add(item(AppActions.DatabaseExpire));
            }
            items.Add(item(AppActions.DatabaseExport));
        }
        if (node.Kind is DatabaseNodeKind.Connection or DatabaseNodeKind.Database or DatabaseNodeKind.Schema or DatabaseNodeKind.Table
            || node.Kind == DatabaseNodeKind.Group && node.Said == "Tables")
        {
            items.Add(item(AppActions.DatabaseImport));
        }
        if (node.Kind is DatabaseNodeKind.Connection or DatabaseNodeKind.Database or DatabaseNodeKind.Schema)
        {
            items.Add(item(AppActions.DatabaseDiagram));
            items.Add(item(AppActions.DatabaseCompare));
        }
        if (node.Target is not null)
        {
            items.Add(item(AppActions.DatabaseShowDdl));
            items.Add(ListMenus.Sub("SQL Scripts", item(AppActions.DatabaseScriptCreate), item(AppActions.DatabaseScriptAlter), item(AppActions.DatabaseScriptDrop)));
        }
        items.Add(item(AppActions.DatabaseConsole));
        if (node.Kind == DatabaseNodeKind.Connection)
        {
            items.Add(item(AppActions.DatabaseNewConsole));
            items.Add(new Separator());
            items.Add(item(AppActions.DatabaseConnect));
            items.Add(item(AppActions.DatabaseRefresh));
            items.Add(new Separator());
            items.Add(item(AppActions.DatabaseReadOnly));
            items.Add(item(AppActions.DatabaseProduction));
            items.Add(new Separator());
            if (CloudSignIns.ProfileOf(node.Source) is not null || CloudSignIns.SignsInToEntra(node.Source))
            {
                items.Add(item(AppActions.DatabaseSignIn));
                items.Add(item(AppActions.DatabaseSignOut));
            }
            items.Add(ListMenus.OnKey(item(AppActions.DatabaseConnectionEdit), ListKeys.EditKey));
            items.Add(item(AppActions.DatabaseConnectionRename));
            items.Add(ListMenus.OnKey(item(AppActions.DatabaseConnectionRemove), ListKeys.RemoveKey));
            items.Add(item(node.Source.Shared ? AppActions.DatabaseConnectionUnshare : AppActions.DatabaseConnectionShare));
        }
        if (node.Kind is not (DatabaseNodeKind.Note or DatabaseNodeKind.Group))
        {
            items.Add(ListMenus.Item("Copy Name", () => IdeErrors.Observe(ClipboardText.CopyAsync(list, node.Title))));
        }
        return items;
    }

    private void Show()
    {
        sharedProblem.Say(controller.SharedProblem);
        markGone.Show(controller.FirstMarkGone);
        List<DatabaseNode> wanted = [.. controller.Sources.Select(s => roots.FirstOrDefault(r => r.Source with { Mark = s.Mark, Apart = s.Apart } == s)
            ?? new DatabaseNode(DatabaseNodeKind.Connection, s.Name, 0, s) { Said = s.IsFolderFiles ? s.Named : null, Database = s.Database })];
        foreach ((DatabaseNode root, DatabaseSource source) in wanted.Zip(controller.Sources))
        {
            root.Mark = source.Mark;
            root.Waits = waits(source);
            root.Detail = DetailOf(source);
            if (root.Source.Mark != source.Mark || root.Source.Apart != source.Apart)
            {
                Follow(root, source);
            }
        }
        if (!wanted.SequenceEqual(roots))
        {
            roots = wanted;
            Filter();
        }
        GreyStop();
        SayEmpty();
    }

    /// <summary>What a connection's row says after its name: what tells it from another of its name, else where it was found,
    /// then its engine, and the server its cloud sign-in goes to or the host it is reached through.</summary>
    private static string DetailOf(DatabaseSource source)
    {
        string where = (source.Apart ?? source.FoundWhere) is { } told ? DatabaseText.Apart(told, source.Engine.Title) : source.Engine.Title;
        where = source.Shared ? $"{where} · shared" : where;
        return source.SignIn is not null ? $"{where} · {LoginServers.Of(source).Shown}"
            : source.Tunnel is { } tunnel ? $"{where} · through {tunnel.Host}" : where;
    }

    /// <summary>What the tree says in place of rows: that the filter leaves none, else that there is no connection yet.</summary>
    private void SayEmpty()
    {
        bool narrowed = roots.Count > 0 && rows.Count == 0;
        empty.Text = narrowed ? "Nothing read so far fits the filter" : controller.Discovered ? "No database connections: none was found in this folder's settings or files" : "Finding this folder's database connections…";
        empty.Offer(!narrowed && controller.Discovered ? AppActions.DatabaseAdd : null, "New Database Connection…");
        empty.IsVisible = roots.Count == 0 || narrowed;
    }

    /// <summary>A connection's rows read through it as it is marked and told apart now, a read-only one's held so.</summary>
    private static void Follow(DatabaseNode node, DatabaseSource now)
    {
        node.Source = node.Source with { Mark = now.Mark, Apart = now.Apart };
        foreach (DatabaseNode under in node.Children ?? [])
        {
            Follow(under, now);
        }
    }

    /// <summary>The rows read so far whose names hold the filter's words, with the rows they stand under; all of them where
    /// it is empty.</summary>
    private void Filter()
    {
        string query = search.Text?.Trim() ?? string.Empty;
        DatabaseNode? chosen = Chosen;
        if (query.Length == 0)
        {
            foreach ((DatabaseNode node, bool open) in left)
            {
                node.IsExpanded = open;
            }
            left.Clear();
            rows.Show([.. TreeRows<DatabaseNode>.Shown(roots, n => n.Children)]);
        }
        else
        {
            List<DatabaseNode> matched = [];
            foreach (DatabaseNode root in roots)
            {
                Match(root, matched);
            }
            rows.Show(matched);
        }
        if (chosen is not null && rows.Contains(chosen))
        {
            list.SelectedItem = chosen;
        }
        else if (query.Length > 0)
        {
            list.SelectedItem = rows.FirstOrDefault(r => Named(r).Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        SayEmpty();

        bool Match(DatabaseNode node, List<DatabaseNode> into)
        {
            int at = into.Count;
            into.Add(node);
            bool any = node.Kind != DatabaseNodeKind.Note && Named(node).Contains(query, StringComparison.OrdinalIgnoreCase);
            foreach (DatabaseNode child in node.Children ?? [])
            {
                any |= Match(child, into);
            }
            if (!any)
            {
                into.RemoveRange(at, into.Count - at);
                return false;
            }
            // Its chevron says what is shown under it, which opening it again would show twice.
            left.TryAdd(node, node.IsExpanded);
            node.IsExpanded = into.Count > at + 1;
            return true;
        }

        // A group's name as its row shows it, a table's as it is.
        static string Named(DatabaseNode node) => node is { Kind: DatabaseNodeKind.Connection, Source.Apart: not null } ? node.Source.Named : node.Said ?? node.Title;
    }

    private Control Row()
    {
        RowGlyphs glyphs = new();
        TextBlock text = new() { VerticalAlignment = VerticalAlignment.Center };
        TextBlock detail = ListRow.BesideText();
        Border production = Tags.Of("production", TokenKeys.Error);
        Border readOnly = Tags.Of("read-only");
        production.Margin = readOnly.Margin = new Thickness(Gaps.Normal, 0, 0, 0);
        // Narrowed, the detail gives way first, then the name; the mark stays whole.
        foreach (Control kept in (Control[])[glyphs, production, readOnly])
        {
            ShrinkingRow.SetKeepsWidth(kept, true);
        }
        // Transparent so the pointer anywhere along the row meets a greyed connection's tip.
        ShrinkingRow line = new() { Height = ListRow.Height, Background = Brushes.Transparent, Children = { glyphs, text, production, readOnly, detail } };
        glyphs.ChevronPressed += (_, e) =>
        {
            if (line.DataContext is DatabaseNode node)
            {
                IdeErrors.Observe(ToggleAsync(node));
                e.Handled = true;
            }
        };
        return line.Showing<DatabaseNode>(node =>
        {
            line.Margin = ListRow.Indent(node.Depth);
            glyphs.HasChevron = node.Expands;
            glyphs.Turned = node.IsExpanded;
            glyphs.IconKey = node.IconKey;
            text.SetValue(TextBlock.TextProperty, node.Said ?? ContainerSecrets.InSaid(node.Title));
            // A connection that waits is listed greyed, its tip saying why, as a choice that cannot be taken is.
            string? waiting = node.Kind == DatabaseNodeKind.Connection ? node.Waits : null;
            text.Classes.Set(StyleClasses.Muted, waiting is not null);
            line.SetValue(ToolTip.TipProperty, waiting);
            detail.SetValue(TextBlock.TextProperty, ContainerSecrets.InSaid(node.Detail));
            detail.TextTrimming = ListRow.CutOf(inMiddle: node is { Kind: DatabaseNodeKind.Connection, Source: { SignIn: not null } or { Tunnel: not null } });
            detail.IsVisible = node.Detail.Length > 0;
            production.IsVisible = node.Kind == DatabaseNodeKind.Connection && node.Mark == DatabaseMark.Production;
            readOnly.IsVisible = node.Kind == DatabaseNodeKind.Connection && node.Mark == DatabaseMark.ReadOnly;
        });
    }
}
