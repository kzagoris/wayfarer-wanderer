using Passenger.Core;

namespace WayfarerWanderer.Jvm;

// What a part of a workspace is, apart from what it is called. An id, a name or a task's path is what a person, a saved
// configuration and the build tool's command line say, and two parts may share one: an included build and a project of the build
// that includes it may both be "tools". A key is made of facts the importer has, so it stays as modules are renamed, reordered or
// joined by others, and nothing takes it apart to learn what it is of.

/// <summary>What is imported as one: a build system's workspace in a folder, by the file it starts at (<c>settings.gradle</c>,
/// <c>pom.xml</c>, <c>.idea/modules.xml</c>) with forward slashes from that folder. The folder is canonical
/// (<see cref="PathNames.Canonical"/>), so one opened by a link or in another case is the same. Profiles and other settings change
/// what an import finds, never whose it is.</summary>
public sealed record JvmOwnerKey(JvmBuildSystem System, string Root, string EntryFile);

/// <summary>A build of an owner, by its canonical folder: the one opened, and each build Gradle includes and each buildSrc. Its
/// path in Gradle's tree of builds is no part of it (<see cref="JvmWorkspaceBuild"/>), as that tells the way it was first
/// reached: a build that two others include has the path of whichever comes first.</summary>
public sealed record JvmBuildKey(JvmOwnerKey Owner, string Root);

/// <summary>A module of a build: Gradle's path of the project in it (<c>:kit</c>, <c>:</c> for its root), or where the module's
/// POM or .iml lies in it (<c>core/pom.xml</c>).</summary>
public sealed record JvmModuleKey(JvmBuildKey Build, string Path);

/// <summary>A source set of a module, by the build tool's own name of it (<c>main</c>), or <c>execution:</c> and the name of the
/// Maven execution that compiles it, which may be <c>main</c> too.</summary>
public sealed record JvmSourceSetKey(JvmModuleKey Module, string Name);

/// <summary>A compilation of a module, by the build tool's own name of what runs it: Gradle's task (<c>compileJava</c>), Maven's goal
/// and execution (<c>compile@default-compile</c>, <c>testCompile@java9</c>, the Kotlin plugin's <c>kotlin:compile@compile</c>), or
/// IntelliJ's <c>main</c> and <c>test</c>. Where only the set it compiles is known, it is the language and that set's
/// (<c>kotlin:main</c>), which no build tool's name is. Its target and Android variant are part of what it is, <c>jvm</c> and none but for
/// those of <see cref="JvmPlatforms"/>.</summary>
public sealed record JvmCompilationKey(JvmModuleKey Module, string Name, string Target = "jvm", string? Variant = null);

/// <summary>A build and what its build tool calls it from the build that was opened: Gradle's <c>:</c>, <c>:tools</c>,
/// <c>:lib:buildSrc</c>. One reached by two routes may be there by both.</summary>
public sealed record JvmWorkspaceBuild(JvmBuildKey Key, string Path);
