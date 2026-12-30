# Code coverage: third-party notices

Wayfarer Wanderer measures which code tests run with JaCoCo 0.8.16. Its jars are shipped unchanged in `coverage/`, under
names of Wayfarer's own, and run as they are: the agent in the tests' JVMs, the report tool in a JVM of its own. The
licence texts this file refers to are beside it: `EPL-2.0.txt`, `BSD-3-Clause.txt` and `MIT.txt`.

| Jar | Published as | Licence | Copyright |
|---|---|---|---|
| `jacoco-agent.jar` | `org.jacoco:org.jacoco.agent:0.8.16:runtime`, Maven Central | EPL-2.0 | Copyright (c) 2009, 2026 Mountainminds GmbH & Co. KG and Contributors |
| `coverage.jar` | `org.jacoco:org.jacoco.cli:0.8.16:nodeps`, Maven Central | EPL-2.0 | Copyright (c) 2009, 2026 Mountainminds GmbH & Co. KG and Contributors |

Both hold a repackaged copy of ASM (BSD-3-Clause, Copyright (c) 2000-2011 INRIA, France Telecom), and `coverage.jar` one of
args4j (MIT, Copyright (c) 2013 Kohsuke Kawaguchi and other contributors).

JaCoCo's source is at <https://github.com/jacoco/jacoco/tree/v0.8.16>.
