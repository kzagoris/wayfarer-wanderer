# What the IDE made of these builds before it read platforms

`android.txt` and `multiplatform.txt` are all that the IDE's own consumers got of an import of `kotlin-android` and `kotlin-multiplatform`, as the code of
commit 504afb7e had it: the views of the model, which file is of which set, launches, tests, the Explorer's marks, and what each language server is told as it
starts and as a build changes. `ProductionView` writes them, with no JDK, task name or empty answer in them, and `KotlinVariantImportTests` compares today's import.

They were made in an archive of that commit, with `ProductionView.cs` and the two fixtures put beside its tests, by a test that imports each fixture and writes
`ProductionView.OfAsync`. A line changes here only where what production gets is meant to change.
