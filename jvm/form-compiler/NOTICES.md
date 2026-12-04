# GUI form compiler: third-party notices

Wayfarer Wanderer compiles and draws IntelliJ GUI Designer forms (`.form`) with JetBrains' own forms compiler. The jars
below are shipped unchanged in `form-compiler/lib/`, beside Wayfarer's `form-compiler.jar`, and in `form-previewer/lib/`,
beside Wayfarer's `form-previewer.jar`. When a project's form is compiled, the
form runtime's classes (`com.intellij.uiDesigner.core`, from `java-gui-forms-rt`) are copied into that project's output
folder, as IntelliJ IDEA does. The licence texts this file refers to are beside it: `Apache-2.0.txt` and
`BSD-3-Clause.txt`.

| Jar | Version | From | Licence | Copyright |
|---|---|---|---|---|
| `java-gui-forms-compiler` | 263.8311.190 | IntelliJ Platform, `java/compiler/forms-compiler` | Apache-2.0 | Copyright 2000-2026 JetBrains s.r.o. and contributors |
| `java-gui-forms-rt` | 263.8311.190 | IntelliJ Platform, `java/compiler/forms-compiler` (runtime) | Apache-2.0 | Copyright 2000-2026 JetBrains s.r.o. and contributors |
| `java-compiler-instrumentation-util` | 263.8311.190 | IntelliJ Platform, `java/compiler/instrumentation-util` | Apache-2.0 | Copyright 2000-2026 JetBrains s.r.o. and contributors |
| `java-compiler-instrumentation-util-java8` | 263.8311.190 | IntelliJ Platform, `java/compiler/instrumentation-util-8` | Apache-2.0 | Copyright 2000-2026 JetBrains s.r.o. and contributors |
| `util-jdom` | 263.8311.190 | IntelliJ Platform's copy of JDOM, `platform/util/jdom` | JDOM licence, below | Copyright (C) 2000-2012 Jason Hunter & Brett McLaughlin |
| `asm-all` | 9.6.1 | IntelliJ's repackaging of ASM (`org.jetbrains.org.objectweb.asm`) | BSD-3-Clause | Copyright (c) 2000-2011 INRIA, France Telecom |
| `forms` (JGoodies Forms) | 1.1-preview | `com.jgoodies:forms`, Maven Central | BSD-3-Clause | Copyright (c) 2002-2006 JGoodies Karsten Lentzsch |
| `annotations` | 26.1.0 | `org.jetbrains:annotations`, Maven Central | Apache-2.0 | Copyright 2000-2026 JetBrains s.r.o. |

The IntelliJ Platform jars come from JetBrains' repository
(<https://cache-redirector.jetbrains.com/intellij-repository/releases>, and `asm-all` from
<https://cache-redirector.jetbrains.com/intellij-dependencies>); their sources are in
<https://github.com/JetBrains/intellij-community>.

## JDOM licence

```
Copyright (C) 2000-2012 Jason Hunter & Brett McLaughlin.
All rights reserved.

Redistribution and use in source and binary forms, with or without
modification, are permitted provided that the following conditions
are met:

1. Redistributions of source code must retain the above copyright
   notice, this list of conditions, and the following disclaimer.

2. Redistributions in binary form must reproduce the above copyright
   notice, this list of conditions, and the disclaimer that follows
   these conditions in the documentation and/or other materials
   provided with the distribution.

3. The name "JDOM" must not be used to endorse or promote products
   derived from this software without prior written permission.  For
   written permission, please contact <request_AT_jdom_DOT_org>.

4. Products derived from this software may not be called "JDOM", nor
   may "JDOM" appear in their name, without prior written permission
   from the JDOM Project Management <request_AT_jdom_DOT_org>.

In addition, we request (but do not require) that you include in the
end-user documentation provided with the redistribution and/or in the
software itself an acknowledgement equivalent to the following:
    "This product includes software developed by the
     JDOM Project (http://www.jdom.org/)."
Alternatively, the acknowledgment may be graphical using the logos
available at http://www.jdom.org/images/logos.

THIS SOFTWARE IS PROVIDED ``AS IS'' AND ANY EXPRESSED OR IMPLIED
WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED WARRANTIES
OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED.  IN NO EVENT SHALL THE JDOM AUTHORS OR THE PROJECT
CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL,
SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES (INCLUDING, BUT NOT
LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF
USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND
ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY,
OR TORT (INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT
OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF
SUCH DAMAGE.

This software consists of voluntary contributions made by many
individuals on behalf of the JDOM Project and was originally
created by Jason Hunter <jhunter_AT_jdom_DOT_org> and
Brett McLaughlin <brett_AT_jdom_DOT_org>.  For more information
on the JDOM Project, please see <http://www.jdom.org/>.
```

This product includes software developed by the JDOM Project (http://www.jdom.org/).

Wayfarer Wanderer is not affiliated with, endorsed by or sponsored by JetBrains s.r.o. IntelliJ and IntelliJ IDEA are
trademarks of JetBrains s.r.o.
