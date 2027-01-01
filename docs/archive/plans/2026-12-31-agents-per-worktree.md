# Agents in several worktrees over one connection

**Status:** Done, 2027-01-01.
**Source:** Passenger `d0f3e6ce7` (the feature) and `92c0fbf23` (its hardening), ported at the end state of both; `962deaf76` judged below. The commit messages are the specification: read them before each phase.

One agent connection often serves several helpers, each in a Git worktree of its own. Today a call about another worktree is refused as outside the open folder. After this port it is answered about that worktree, by the person's window there or by a Wayfarer with no window.

## Behaviour

1. A call that names a path in another worktree of the open repository is answered about that worktree, with full paths. `within` does it for calls that name only a symbol (`find_symbol`, `definition`, `symbol_info`) or nothing (`workspace`).
2. A worktree counts only if Git lists it, its `.git` leads back to the repository at each call, and it is trusted. A person's no stands. If Git can't list the worktrees, or one call names places in two, the call is refused; the open folder never answers for it.
3. The person's window on that worktree answers first, under its own rules. Otherwise a headless child does. No window opens and nobody is asked.
4. Beside a person, a call they would have to approve is refused when no window of theirs is on the worktree. An agent's own `--mcp` Wayfarer lets its child change code there.
5. A child trusts only its worktree's top. It ends after 20 idle minutes, and with everything it started when its parent, the agent's access, the trust or the worktree goes. A worktree removed and made again under one name gets a new child.
6. At most 2 to 4 children run on the machine, whichever agent's. Only one with no call for 2 minutes makes room; otherwise the call is refused and names nobody's folder. Two first calls at once share one start.
7. A worktree whose window was started with `--no-mcp` is closed to agents.
8. Once an agent on the connection has used a worktree, an answer about the open folder to a call that names no place says which folder it is of.

## Decisions

### A child and a window on one worktree

A `--mcp` Wayfarer keeps no state (`EditorApplication.State` is null). So it takes no lock in `open-worktrees/`, reads and writes no window state, and gives its language servers private data folders that go when it ends. A child therefore never stops the person from opening or removing the worktree.

- Each call looks for the person's window first, so calls move to a window as soon as one is open and let the agent in.
- **Differs from upstream:** once such a window is there, the child ends after its running calls (done). Upstream leaves it idle for up to 20 minutes. Here it would hold about 8 GB and compete with the window's Gradle.
- A child saves each edit at once. A save can still fail (the disk changed, or is full), and then the child alone holds that text. So a child whose save failed puts the file back as it was and says the edit was not made (done). No child is ended for another's sake (a window, room, idleness, another folder) while a file in it is unsaved, or while it can't say whether one is (done). One that stays so ends with its agent. Withdrawn trust or access, a `--no-mcp` window and a removed worktree end it at once all the same.
- A window on a folder inside what the child has open answers for that folder, and leaves the child for the rest. A window that opens while a child starts takes the call it starts for.
- `--no-mcp` closes the worktree to an agent's own `--mcp` Wayfarer too, not only to attached agents as upstream does (done). `--headless` still refuses `--no-mcp`.

### Language servers, Gradle and Maven

- A child sets `EditorWindow.StartsLanguageServersOnOpen = false`. The first question about code starts JDT LS or the Kotlin server through `StartedClientAsync`. `diagnostics` for a folder reads the Problems list, so in a child it starts the servers the folder needs first.
- **Measured trap:** Gradle and Kotlin daemons outlive the Wayfarer that started them. After `--mcp` on jadx ended (exit 0 in 3.5 s), two Gradle and two Kotlin daemons, about 4.6 GB, still ran. Killing the child's process family does not reach them.
- So a child gets its own Gradle daemon registry, a private folder under its temporary folder: `-Dorg.gradle.daemon.registry.base=<folder>` for wrapper runs (through `GRADLE_OPTS`; measured to work) and `DefaultGradleConnector.daemonBaseDir` for the project host. On teardown the daemons in that registry are ended by process id and start time, then their Kotlin daemons. This also keeps the child from ending the person's builds: two Wayfarers that share a daemon can cancel each other's work.
- That property is internal to Gradle ([GRADLE-2408](https://issues.gradle.org/browse/GRADLE-2408); [daemon documentation](https://docs.gradle.org/userguide/gradle_daemon.html)). **Checked with a real 9.7.1 wrapper:** it is honoured from `GRADLE_OPTS`, also for a folder with spaces in its name, and a Gradle daemon leads a process group that its Kotlin daemon stays in. `-Dkotlin.daemon.options=runFilesPath=<folder>` keeps the Kotlin daemon to the child too, so no other build joins it. `PrivateDaemons` ends each daemon the folder lists (SIGTERM, then its group after a second) and deletes the folder, which alone ends both kinds within about 3 s. The parent does the same for a child that was killed. A Gradle that ignores the folder keeps its own idle end, and the log says so.
- Maven needs nothing more: nothing in Wayfarer starts `mvnd`.
- **A child asks nobody.** Opening a folder that is not trusted asks a question in a window; in a child nobody could answer it, and the call hung. `EditorWindow.AnswersForWorktree` opens it in safe mode instead.

| Kept in | Shared between worktrees? |
| --- | --- |
| `build/`, `target/`, `.gradle/`, `.wayfarer/` | No, inside each worktree |
| JDT LS and Kotlin server data | No, a private folder for each child, deleted at its end |
| Gradle daemon registry | No, private to each child |
| `~/.gradle/caches`, `~/.m2` | Yes. Gradle locks its caches. Maven's local repository is shared today by any two Wayfarers, so a child adds no new hazard |
| Settings | Read by the child, written only by the person's Wayfarer |

### Memory for each child

Measured on this machine (4 cores, 39 GB) with a Debug `--mcp` Wayfarer: open, `find_symbol`, `diagnostics`, `usages`, `build`. The figure is PSS over the whole family, daemons included.

| Project | Opened | After code questions | After a build | Peak |
| --- | --- | --- | --- | --- |
| jadx (2040 Java, 39 Kotlin files) | 3.0 GB | 8.3 GB | 8.4 GB | 8.9 GB |
| proxenos (188 Kotlin files, Android) | 2.8 GB | 5.1 GB | 7.2 GB | 7.7 GB |
| halo (1499 Java files) | 1.1 GB | 2.1 GB | 3.2 GB | 3.3 GB |

On jadx: Gradle daemons 3.2 GB, Kotlin server 2.2, Kotlin daemons 1.4, JDT LS 1.1, project host 0.2, Wayfarer 0.3. One run each, on a machine doing other work.

`WorktreeRoom.Each` is **8 GB**, against upstream's 5. The limit stays "a quarter of the memory, at least 2, at most 4": 2 children up to 95 GB, 3 from 96 GB, 4 from 128 GB. Two on a 16 GB machine is more than it can hold if both build; the limit of 2 is upstream's and the approved behaviour, and a child that only reads code takes far less.

### Naming a worktree for a build

Upstream's `build` and `run` take a project's path. Wayfarer's take a Gradle or Maven module's name, or a run configuration's, so nothing in them can name a worktree. A full path is therefore a place in `module` as well (`McpTools.Places`), which routes `build`, `tests_run`, `library_add`, `project_structure` and the searches. Those tools take a module's folder, and the worktree's top for the whole build. `run`, `debug_start`, `profile`, `tests_list` and `terminal_run` stay the open folder's, and say so once a worktree is in use.

### Links, attaching, updates and permissions

- **Linked folders:** a build linked from outside the worktree is not trusted in a child, because `TrustOnly` makes `WorkspaceTrust.Lends` false. In practice a child has no links at all: the list is kept in the window's own state, which a `--mcp` Wayfarer does not have. A symbolic link that leads out of the worktree is refused as outside.
- **`--mcp-attach` joining** chooses its window as before. The worktree is chosen per call, after that.
- **Two legs:** when a window says "elsewhere", the relay sends the call on. The second leg must pass `agentTransport.TryForward` again, or a call could be forwarded while an update is under way.
- **Updates:** `Follow` ends the children before the relay starts its successor. Children run through the same installed program path, as `InstalledApp` finds it; on an AppImage each holds the old image mounted until it ends. The updater must not count children as other copies in use (`WorktreeClaims.Holds`).
- **Permissions:** the agent is let in by the window it is attached to before anything about a worktree is said. An "allow" given in one window never covers a change in another worktree.
- **Held reads** belong to a window's connection. A person's window on the worktree applies its own; a child holds none, as nobody is there to ask.

## What does not apply

| Upstream | Why not |
| --- | --- |
| `962deaf76`: a repository setting can't turn on solution-wide analysis in a child | Wayfarer has no repository settings and no solution-wide analysis. A child reads only the person's settings |
| Solutions, projects and solution filters in `Opens` and `WhyNotOpened` | Wayfarer opens folders only. The folder at the same path below the worktree is opened, never one that leads out |
| Leaving a solution unanalysed until its problems are asked for | Replaced by not starting language servers on open |
| Godot, NuGet, telemetry, `debug_set_next_statement`, `app_details`, `app_binding_errors` | Not in Wayfarer |
| `node` as a place | No dependency-map tool |
| `Words` localisation | Wayfarer's agent text is English literals |
| One process with several windows | Each Wayfarer window is a process, so a socket or `.shut` file names one window |

## Files

| Upstream (`src/Passenger.App/`) | Wayfarer (`src/WayfarerWanderer.App/`) | Phase |
| --- | --- | --- |
| `Mcp/WorktreeRouter.cs`, `Mcp/Elsewhere.cs` | same names in `Mcp/` | 1 |
| `Mcp/WorktreeRoom.cs`, `Mcp/WorktreeClaims.cs` | same names in `Mcp/` | 1 |
| `Mcp/McpTools.cs`: `Places`, `OfTheOpenFolder`, `OfNoFolder` | `Mcp/McpTools.cs` | 1 |
| `Mcp/AgentCall.cs`: `NamesInFull`, `LeftOut` | `Mcp/AgentCall.cs` | 1 |
| `Mcp/AgentSocket.cs`: `ConnectedTool.ElsewhereAsync`, `Whole` | `Mcp/AgentSocket.cs`, one path for both kinds of connection, with the workspace checked again after routing | 1 |
| `Mcp/PassengerTools.cs`: `within`, `Resolve`, `Relative` | `Mcp/WayfarerTools.cs`, `WayfarerTools.Code.cs` | 1 |
| `PASSENGER_WORKTREE_*`, meta key, notification | `Mcp/McpNames.cs` (`WAYFARER_WORKTREE_IDLE_MS`, `WAYFARER_WORKTREE_RESTING_MS`) | 1 |
| `Mcp/WorktreePassengers.cs`, `Mcp/PassengerPeer.cs` | `Mcp/WorktreeWayfarers.cs`, `Mcp/WayfarerPeer.cs` | 2 |
| `Mcp/McpHost.cs`: `TrustOnly`, idle end | `Mcp/McpHost.cs` (`RunStdio`) | 2 |
| `Mcp/McpProxy.cs`: `ThereAsync`, `WorktreeVariable`, `Leave`, `Follow` | `Mcp/McpProxy.cs` (`WAYFARER_WORKTREE`; `WAYFARER_STARTED_FOR=worktree`) | 2 |
| none | `ProjectHost.cs`, `GradleEvaluator`, wrapper runs: private daemon registry | 2 |
| Updater's other copies | `Updates/Updater.cs` | 2 |
| `Mcp/ShutWindow.cs`, `MainWindow.Agents.cs` | `Mcp/ShutWindow.cs`, `EditorWindow.Agents.cs`; add `.shut` to `McpHost.Remove` | 3 |
| `MainWindow.Worktrees.cs` | `EditorWindow.Worktrees.cs`: `WorktreeClaims.RemovingAsync`; `SameInWorktree` must stay inside the worktree once canonical | 3 |
| `MainWindow.Trust.cs`, `MainWindow.Session.cs`, `Elsewhere.TrustTakenBack` | `EditorWindow` trust and access code, `AgentSocket.ServeAsync` | 3 |

`Core` and `Vcs` parts are already vendored: `WorkspaceTrust.TrustsWorktree`, `WorkTreeTops`, `TrustOnly`, `Worktrees.CommonOf`, `Git.LinkedWorktreesStamp`, `WorktreeFoldersAsync`.

## Phases and tests

Every phase ends with `fast` plus the touched MCP classes, and a commit.

1. **Routing and refusals.** `McpWorktreesTests` (places, `within`, links, planted and fake worktrees, forged marks, two worktrees in one call, Git failing to list, removal straight after a call, untrusted, a person's no, a person's window), `WorktreeRoomTests`, `WorktreeClaimsTests`. Until children exist, a call about a worktree is refused with how to connect an agent there.
2. **Children.** Two agents at once, each seeing its own edits; a change in one worktree only; the refusal when every child is busy and the room made by one at rest; two first calls sharing one start; idle end; no daemon, server or temporary folder left; a link out of the worktree; the AppImage relay. Tested in phase 4: a child started from an AppImage, an update that follows while a child runs, and `tests_run`, `library_add` and `project_structure` given a module's folder.
3. **The person's windows.** Handing calls over and ending the child; unsaved text answered; `--no-mcp`; Remove Worktree with a child on it; trust and access withdrawn while a child starts, answers or waits. Done. Trust taken back ends every child of the relay, not only that worktree's. Remove Worktree is refused where a child does not end, or may still start.
4. **Finish.** Agent instructions (4096 characters at most), wording of the "which folder" note, docs, adversarial review, `full --parallel`, the triage entry moved to ported, this plan archived. Done. The review's fixes: daemons end by the watchdog where the child and its parent are killed; `tests_run` with `debug` is refused for another worktree, as the debugger's tools are the open folder's; a relay waits for what it started for windows it has left too; a child just used is not ended as one at rest; a child asked again for its room is asked anew; a cancelled call waits at most 5 s to say so; a window that connects late is let go; a look at the children that fails is tried again. From its second pass: debugging is refused before any window takes the call; a failed look for windows lets the child go; an agent that gives up waiting for room leaves the question to its owner, as another may wait on it. Declined: a size limit on Wayfarer's own small state files, and a stricter order check in the AppImage test.

## Risks

- **Answering about the wrong code.** A mark only Wayfarer sets, checked by the one that answers; the disk looked at on every call; no fallback to the open folder.
- **Processes left behind.** The daemon registry above; a claim names process id and start time, so a reused id is never killed.
- **Trust taken back while a call is on its way.** The router records the worktree before it checks trust, so the change is seen by the check or by `TrustTakenBack`.
- **A no only the settings file keeps.** Wayfarer does not load every kept refusal into `WorkspaceTrust`, so the router asks the kept answers too. A new no raises no `WorkspaceTrust.Changed`, so the window tells its relays as it writes the answers, and each running child's owner reads the file every second (`KeptTrust`). While that file can't be read, calls are refused and a running child is left.
- **Folder switched during a call.** `StillAt` is checked again after routing and before anything runs.
- **Memory.** 8 GB each, and the minimum of 2 stands on small machines.
- **Tool list.** `within` changed four tools' schemas and `UnlinkedMcpTests.ToolsAtTheBase`.
