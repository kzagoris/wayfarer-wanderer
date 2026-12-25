namespace WayfarerWanderer.Tests;

public sealed partial class UnlinkedJavaModelTests
{
    /// <summary>What <see cref="Opened"/> came to on 4fb74d1c, written by it there.</summary>
    internal static readonly string AtTheBase = """"
        {"name":"core.main","set":"core:main","module":"core","moduleRoot":"<root>/core","test":false,"roots":[{"path":"<root>/core/src/main/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[],"jdk":null,"level":17,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"core.test","set":"core:test","module":"core","moduleRoot":"<root>/core","test":true,"roots":[{"path":"<root>/core/src/test/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[{"project":"core.main","path":null,"sources":null,"closed":false,"module":false}],"jdk":null,"level":17,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"core.extra","set":"core:extra","module":"core","moduleRoot":"<root>/core","test":false,"roots":[{"path":"<root>/core/src/extra/java","includes":[],"excludes":[],"generated":false,"shared":false},{"path":"<root>/core/src/main/java","includes":[],"excludes":[],"generated":false,"shared":true}],"entries":[],"jdk":null,"level":11,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"app.main","set":"app:main","module":"app","moduleRoot":"<root>/app","test":false,"roots":[{"path":"<root>/app/src/main/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[{"project":"core.main","path":null,"sources":null,"closed":false,"module":false},{"project":null,"path":"<root>/libs/library.jar","sources":null,"closed":false,"module":false}],"jdk":null,"level":21,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"a.b.main","set":"a b:main","module":"a b","moduleRoot":"<root>/a b","test":false,"roots":[{"path":"<root>/a b/src/main/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[],"jdk":null,"level":21,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"a.b.main~afa79f93","set":"a.b:main","module":"a.b","moduleRoot":"<root>/a.b","test":false,"roots":[{"path":"<root>/a.b/src/main/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[],"jdk":null,"level":21,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"name":"main","set":".:main","module":".","moduleRoot":"<root>","test":false,"roots":[{"path":"<root>/src/main/java","includes":[],"excludes":[],"generated":false,"shared":false}],"entries":[],"jdk":null,"level":21,"release":true,"preview":false,"parameters":false,"encoding":null,"modular":false,"addExports":[],"addReads":[],"processing":null}
        {"revision":3,"session":"s","projects":[]}
        The folder <root>/core/src/main/java is in 2 source sets (core:main, core:extra): the Java server opens its files in core:main.
        The Java language server has core only in part: it is incomplete
        app is compiled as Java 21, and the Java language server knows Java up to 17.
        a b is compiled as Java 21, and the Java language server knows Java up to 17.
        a.b is compiled as Java 21, and the Java language server knows Java up to 17.
        . is compiled as Java 21, and the Java language server knows Java up to 17.
        """".ReplaceLineEndings("\n");
}
