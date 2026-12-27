# What the Java server is given of these builds

Each file is the Java server's projects of one build, as `EffectiveContexts` writes them: a fixture as it is imported, once it is built, and with a folder of classes for
each set that has Kotlin; or a model that a test of `JavaProjectionParityTests` makes by hand, by the test's name. `JavaProjectionParityTests` compares today's with them.

They were made at commit 1b9ae8d1, in runs in which the projection of before the shared contexts, which the tests still had then, made the same of every fixture.
No line names a machine: the JDK is `<jdk>`, the repositories are `<gradle>` and `<maven>`, a library's sources are `<gradle>` or `<maven>`, as its jar is, whether they were fetched or not, and a hash in
a name is told by its place. The test checks the JDK and the sources by their rules, against the disk.

`gradle-layouts` asks for Java 22 and Java 8, and Gradle resolves nothing of a project whose JDK is not there. `gradle-layouts-without-java-8-imported` is of a machine that lacks Java 8 alone, and is
compared only there, once the import has said that this is what it lacks. A machine with both is held to the fixture's `expected-model.json`. `gradle-layouts-whole-imported` is of a copy that asks for a JDK that
is there, so it is compared everywhere; it was made in phase 16, and its import is held to `expected-model.json` first.

A line changes here only where what the server gets is meant to change. A run writes what it got to `artifacts/test-results/java-projection`, in the same form.
