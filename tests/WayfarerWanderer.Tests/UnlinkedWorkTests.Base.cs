namespace WayfarerWanderer.Tests;

public sealed partial class UnlinkedWorkTests
{
    /// <summary>What each case said on 4fb74d1c, written by it there.</summary>
    private static readonly Dictionary<string, string> AtTheBase = new()
    {
        ["Gradle debug test"] = """"
            start in <root>: <root>\gradlew.bat :app:test --console=plain --tests demo.AppTest.works -I <app>\Gradle\test-reports.gradle -Dwayfarer.testReports=<root>\.wayfarer\test-results\<id> -Dwayfarer.testDebugPort=<port> -Dwayfarer.testTask=:app:test
              JAVA_HOME=<root>\jdk
            event: resumed
            event: debug ended
            event: build ran
            event: tests ended 1, cancelled False: 
            event: build ran
            end: done
            adapters 1, of the model True
            debugger: attach: Request 'attach' is not supported. | attach: Request 'attach' is not supported.
            recorded: nothing: 
            build window:
              Error: attach: Request 'attach' is not supported.
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
        ["Gradle debug"] = """"
            start in <root>: <root>\gradlew.bat :app:classes --console=plain
              JAVA_HOME=<root>\jdk
            event: build ran
            event: build ran
            event: resumed
            event: debug ended
            end: done
            adapters 1, of the model True
            debugger: Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified. | Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified.
            recorded: nothing: 
            build window:
              Error: Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified.
            debug console, without its spaces: Cannotstartjava.exe:Couldnotstartterminalprocess<root>\jdk\bin\java.exe-agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port>-Xmx64m-cp<root>\app\out\main;<root>\lib\out\maindemo.Appa"bc":Thesystemcannotfindthefilespecified.
            """".ReplaceLineEndings("\n"),
        ["Gradle profile test"] = """"
            jcmd for the model, :app
            start in <root>: <root>\gradlew.bat :app:test --console=plain --tests demo.AppTest.works -I <app>\Gradle\test-reports.gradle -Dwayfarer.testReports=<root>\.wayfarer\test-results\<id> -Dwayfarer.testJvmArgs=["-Xlog:jfr*=error","-Xlog:jfr*=error:file=<root>\state\profiler\pids\<id>\pid-%p","-XX:StartFlightRecording=name=wayfarer-<id>,filename=<root>\state\profiler\recordings\AppTest.works-<when>.jfr,settings=<app>\Profiling\wayfarer-default.jfc,dumponexit=true"] -Dwayfarer.testTask=:app:test
              JAVA_HOME=<root>\jdk
            event: build ran
            event: build ran
            event: outcomes changed
            event: tests ended 0, cancelled False: app demo.AppTest.works Passed
            end: done
            adapters 0, of the model False
            debugger:  | 
            recorded: AppTest.works: AppTest.works ended, file False
            build window:
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
        ["Gradle profile"] = """"
            jcmd for the model, :app
            event: build ran
            end: exit code 0
            adapters 0, of the model False
            debugger:  | 
            recorded: App: App ended, file False
            build window:
              Running app…
              asked :app:wayfarerRun "--console=plain" -I <app>\Gradle\run.gradle "-Dwayfarer.run={"project":":app","main":"demo.App","sourceSet":"main","args":["a","b c"],"jvmArgs":["-Xlog:jfr*=error","-Xlog:jfr*=error:file=<root>\state\profiler\pids\<id>\pid-%p","-XX:StartFlightRecording=name=wayfarer-<id>,filename=<root>\state\profiler\recordings\App-<when>.jfr,settings=<app>\Profiling\wayfarer-default.jfc,dumponexit=true","-Xmx64m"],"env":{},"workingDir":"<root>\app"}" --no-configuration-cache
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
        ["Maven debug test"] = """"
            start in <root>: <root>\mvnw.cmd -pl app -am test -Dtest=demo.AppTest#works -Dsurefire.reportNameSuffix=wayfarer-<id> -Dsurefire.failIfNoSpecifiedTests=false -Dmaven.surefire.debug=-agentlib:jdwp=transport=dt_socket,server=y,suspend=y,address=127.0.0.1:<port> -DforkCount=1 -DreuseForks=true
              JAVA_HOME=<root>\jdk
            event: resumed
            event: debug ended
            event: build ran
            event: tests ended 1, cancelled False: 
            event: build ran
            end: done
            adapters 1, of the model True
            debugger: attach: Request 'attach' is not supported. | attach: Request 'attach' is not supported.
            recorded: nothing: 
            build window:
              Error: attach: Request 'attach' is not supported.
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
        ["Maven debug"] = """"
            start in <root>: <root>\mvnw.cmd -pl app -am process-classes
              JAVA_HOME=<root>\jdk
            event: build ran
            event: build ran
            event: resumed
            event: debug ended
            end: done
            adapters 1, of the model True
            debugger: Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified. | Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified.
            recorded: nothing: 
            build window:
              Error: Cannot start java.exe: Could not start terminal process <root>\jdk\bin\java.exe -agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port> -Xmx64m -cp <root>\app\out\main;<root>\lib\out\main demo.App a "b c": The system cannot find the file specified.
            debug console, without its spaces: Cannotstartjava.exe:Couldnotstartterminalprocess<root>\jdk\bin\java.exe-agentlib:jdwp=transport=dt_socket,server=n,suspend=y,address=127.0.0.1:<port>-Xmx64m-cp<root>\app\out\main;<root>\lib\out\maindemo.Appa"bc":Thesystemcannotfindthefilespecified.
            """".ReplaceLineEndings("\n"),
        ["Maven profile test"] = """"
            jcmd for the model, :app
            start in <root>: <root>\mvnw.cmd -pl app -am test -Dtest=demo.AppTest#works -Dsurefire.reportNameSuffix=wayfarer-<id> -Dsurefire.failIfNoSpecifiedTests=false -Dmaven.surefire.debug='-Xlog:jfr*=error' '-Xlog:jfr*=error:file=<root>\state\profiler\pids\<id>\pid-%p' '-XX:StartFlightRecording=name=wayfarer-<id>,filename=<root>\state\profiler\recordings\AppTest.works-<when>.jfr,settings=<app>\Profiling\wayfarer-default.jfc,dumponexit=true' -DforkCount=1 -DreuseForks=true
              JAVA_HOME=<root>\jdk
            event: build ran
            event: build ran
            event: outcomes changed
            event: tests ended 0, cancelled False: app demo.AppTest.works Passed
            end: done
            adapters 0, of the model False
            debugger:  | 
            recorded: AppTest.works: AppTest.works ended, file False
            build window:
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
        ["Maven profile"] = """"
            jcmd for the model, :app
            start in <root>: <root>\mvnw.cmd -pl app -am process-classes
              JAVA_HOME=<root>\jdk
            event: build ran
            event: build ended True
            event: build ended False
            event: build ran
            end: exit code 1
            adapters 0, of the model False
            debugger:  | 
            recorded: nothing: 
            build window:
              Building app…
              Build succeeded in <time>.
              Build failed: <root>\jdk\bin\java.exe was not found
            debug console, without its spaces: 
            """".ReplaceLineEndings("\n"),
    };
}
