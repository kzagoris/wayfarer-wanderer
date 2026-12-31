namespace WayfarerWanderer.Tests;

public sealed partial class UnlinkedMcpTests
{
    /// <summary>The SHA-256 of the list of tools as 4fb74d1c gave it, but for the words of request_full_access and settings_set on allowing a tool, those of run on shell commands, and within of workspace, find_symbol, symbol_info and definition: each tool as JSON, in order, a line each.</summary>
    private const string ToolsAtTheBase = "9392E8AA347F4AA4F842DFA172C5D749FE43BD41B1FC5764F444B1EA4628C683";

    /// <summary>What each call was answered on 4fb74d1c, and after <c>&gt;</c> what the wrapper was asked, written by it there.</summary>
    private static readonly string AnswersAtTheBase = """""
        workspace {}
          {"folder":"<root>","buildSystem":"Gradle","modules":[{"name":"app","path":"app","sourceRoots":["app\\src\\main\\java (Java)","app\\src\\test\\java (Java tests)"]},{"name":"core","path":"core","sourceRoots":["core\\src\\main\\java (Java)","core\\src\\test\\java (Java tests)"]}],"runConfigurations":["app: example.Main (chosen)","app: example.Onlyapp","core: example.Main","core: example.Onlycore"],"openFiles":[],"activeFile":null,"trust":"trusted","import":"read","languageServers":["Java (JDT LS): not running","Kotlin (kotlin-lsp): not running"],"caret":null,"more":null}
        build {}
          {"succeeded":true,"message":"Build succeeded in <time>","errors":0,"warnings":0,"problems":[],"output":null,"more":null}
          > ran|classes "--console=plain"
        build {"module":"core"}
          {"succeeded":true,"message":"Build succeeded in <time>","errors":0,"warnings":0,"problems":[],"output":null,"more":null}
          > ran|:core:classes "--console=plain"
        build {"module":"core","task":"check --info"}
          {"succeeded":true,"message":"Build succeeded in <time>","errors":0,"warnings":0,"problems":[],"output":null,"more":null}
          > ran|:core:check "--console=plain" --info
        build {"module":"none"} refused
          No module is named 'none'; workspace lists: app, core
        build {"module":"core (server)"} refused
          No module is named 'core (server)'; workspace lists: app, core
        build {"task":"clean"}
          {"succeeded":true,"message":"Build succeeded in <time>","errors":0,"warnings":0,"problems":[],"output":null,"more":null}
          > ran|clean "--console=plain"
        build {"task":":core:check"}
          {"succeeded":true,"message":"Build succeeded in <time>","errors":0,"warnings":0,"problems":[],"output":null,"more":null}
          > ran|:core:check "--console=plain"
        run {"configuration":"core: example.Main"}
          {"running":false,"exitCode":0,"status":"core: example.Main exited with code 0","output":"\nProcess finished with exit code 0"}
          > ran|:core:wayfarerRun "--console=plain" -I <app>\Gradle\run.gradle "-Dwayfarer.run={"project":":core","main":"example.Main","sourceSet":"main","args":[],"jvmArgs":[],"env":{},"workingDir":"<root>\core","started":"<started>"}" --no-configuration-cache
        run {"configuration":"Onlyapp","arguments":"a \u0022b c\u0022"}
          {"running":false,"exitCode":0,"status":"app: example.Onlyapp exited with code 0","output":"\nProcess finished with exit code 0"}
          > ran|:app:wayfarerRun "--console=plain" -I <app>\Gradle\run.gradle "-Dwayfarer.run={"project":":app","main":"example.Onlyapp","sourceSet":"main","args":["a","b c"],"jvmArgs":[],"env":{},"workingDir":"<root>\app","started":"<started>"}" --no-configuration-cache
        run {"configuration":"Main"} refused
          More than one main class matches 'Main': app: example.Main, core: example.Main
        run {"configuration":"core (server): example.Main"} refused
          No run configuration 'core (server): example.Main' was found; workspace lists: app: example.Main (chosen), app: example.Onlyapp, core: example.Main, core: example.Onlycore
        run {"configuration":"nothing"} refused
          No run configuration 'nothing' was found; workspace lists: app: example.Main (chosen), app: example.Onlyapp, core: example.Main, core: example.Onlycore
        run {}
          {"running":false,"exitCode":0,"status":"example.Main exited with code 0","output":"\nProcess finished with exit code 0"}
          > ran|:app:wayfarerRun "--console=plain" -I <app>\Gradle\run.gradle "-Dwayfarer.run={"project":":app","main":"example.Main","sourceSet":"main","args":[],"jvmArgs":[],"env":{},"workingDir":"<root>\app","started":"<started>"}" --no-configuration-cache
        debug_start {"configuration":"nothing"} refused
          No run configuration 'nothing' was found; workspace lists: app: example.Main (chosen), app: example.Onlyapp, core: example.Main, core: example.Onlycore
        profile {"configuration":"none: Main"} refused
          No run configuration 'none: Main' was found; workspace lists: app: example.Main (chosen), app: example.Onlyapp, core: example.Main, core: example.Onlycore
        tests_list {}
          [{"name":"example.MainTest.works","state":"notRun","location":"app\\src\\test\\java\\example\\MainTest.java:5","module":"app:test"},{"name":"example.CoreTest.alone","state":"notRun","location":"core\\src\\test\\java\\example\\CoreTest.java:5"},{"name":"example.MainTest.works","state":"notRun","location":"core\\src\\test\\java\\example\\MainTest.java:5","module":"core:test"}]
        tests_run {}
          {"summary":"No tests ran","passed":0,"failed":0,"skipped":0,"failures":[],"output":null,"more":null}
          > ran|test "--console=plain" -I <app>\Gradle\test-reports.gradle "-Dwayfarer.testReports=<root>\.wayfarer\test-results/<id>"
        tests_run {"module":"core"}
          {"summary":"No tests ran","passed":0,"failed":0,"skipped":0,"failures":[],"output":null,"more":null}
          > ran|:core:test "--console=plain" -I <app>\Gradle\test-reports.gradle "-Dwayfarer.testReports=<root>\.wayfarer\test-results/<id>"
        tests_run {"module":"none"} refused
          No module is named 'none'; workspace lists: app, core
        tests_run {"filter":"MainTest"} refused
          More than one test class matches 'MainTest': app:test: example.MainTest, core:test: example.MainTest
        tests_run {"filter":"MainTest","module":"app"}
          {"summary":"No tests ran","passed":0,"failed":0,"skipped":0,"failures":[],"output":null,"more":null}
          > ran|:app:test "--console=plain" --tests example.MainTest -I <app>\Gradle\test-reports.gradle "-Dwayfarer.testReports=<root>\.wayfarer\test-results/<id>"
        tests_run {"filter":"CoreTest#alone"}
          {"summary":"No tests ran","passed":0,"failed":0,"skipped":0,"failures":[],"output":null,"more":null}
          > ran|:core:test "--console=plain" --tests example.CoreTest.alone -I <app>\Gradle\test-reports.gradle "-Dwayfarer.testReports=<root>\.wayfarer\test-results/<id>"
        tests_run {"filter":"zzz"} refused
          Which module's tests 'zzz' means is not known: name one with module
        find_in_files {"text":"class Main","scope":"module","module":"core"}
          {"count":2,"capped":false,"matches":[{"path":"core\\src\\main\\java\\example\\Main.java","line":3,"column":8,"text":"public class Main {"},{"path":"core\\src\\test\\java\\example\\MainTest.java","line":3,"column":1,"text":"class MainTest {"}],"stopped":null,"more":null}
        find_in_files {"text":"class Main","scope":"module","module":"none"} refused
          No module is named none: workspace lists them
        project_structure {}
          {"root":"<root>","name":"<name>","buildSystem":"Gradle","editable":false,"languageLevel":null,"compilerOutput":null,"modules":[{"id":"app","name":"app","path":"app","jdk":null,"inheritsProjectJdk":false,"languageLevel":null,"sourceFolders":[{"path":"app\\src\\main\\java","kind":"MainJava"},{"path":"app\\src\\test\\java","kind":"TestJava"}],"dependencies":[],"problems":[]},{"id":"core","name":"core","path":"core","jdk":null,"inheritsProjectJdk":false,"languageLevel":null,"sourceFolders":[{"path":"core\\src\\main\\java","kind":"MainJava"},{"path":"core\\src\\test\\java","kind":"TestJava"}],"dependencies":[],"problems":[]}],"libraries":[]}
        library_add {"coordinates":"org.example:lib:1.0","module":"none"} refused
          No module named 'none'; modules are: app, core
        library_add {"coordinates":"org.example:lib:1.0","module":"core"}
          {"coordinates":"org.example:lib:1.0","buildSystem":"Gradle","modules":["core"],"scope":"implementation","files":["core\\build.gradle"],"message":"Added org.example:lib:1.0 to core\\build.gradle"}
        plugins { id 'java' }

        dependencies {
            implementation 'org.example:lib:1.0'
        }

        workspace {}
          {"folder":"<root>","buildSystem":"Gradle","modules":[{"name":"app","path":"app","sourceRoots":["app\\src\\main\\java (Java)","app\\src\\test\\java (Java tests)"]},{"name":"core","path":"core","sourceRoots":["core\\src\\main\\java (Java)","core\\src\\test\\java (Java tests)"]}],"runConfigurations":["app: example.Main","app: example.Onlyapp","core: example.Main (chosen)","core: example.Onlycore"],"openFiles":["core\\src\\main\\java\\example\\Main.java","core\\build.gradle"],"activeFile":"core\\src\\main\\java\\example\\Main.java","trust":"trusted","import":"read","languageServers":["Java (JDT LS): Starting…","Kotlin (kotlin-lsp): not running"],"caret":"1:1","more":null}
        """"".ReplaceLineEndings("\n");
}
