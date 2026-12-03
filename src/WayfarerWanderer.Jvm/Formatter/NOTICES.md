# Java formatter profile

`intellij-java.xml` is the Eclipse formatter profile Wayfarer hands to JDT LS so that Reformat Code lays Java out
the way IntelliJ IDEA does by default.

- It is adapted from OpenIDEA's `crates/ide-lsp/src/jdtls/intellij.xml`
  (<https://github.com/l0ng-ai/openidea>, commit `27164e8`), licensed under the Apache License 2.0
  (`Apache-2.0.txt`, shipped beside this file in `notices/JavaFormatter/`). Copyright 2026 OpenIDEA contributors. Wayfarer renamed the profile and
  rewrote its header comment.
- OpenIDEA took its values from IntelliJ IDEA's code style defaults in
  <https://github.com/JetBrains/intellij-community> (commit `8fe3709d185cd13053d17b76d9690aef674d4268`), licensed
  under the Apache License 2.0. Copyright 2000-2026 JetBrains s.r.o. and contributors.

Wayfarer Wanderer is not affiliated with, endorsed by or sponsored by JetBrains s.r.o. IntelliJ and IntelliJ IDEA are
trademarks of JetBrains s.r.o.
