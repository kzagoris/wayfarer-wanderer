package wayfarer.jdtls;

import java.io.IOException;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.MessageDigest;
import java.security.NoSuchAlgorithmException;
import java.util.ArrayList;
import java.util.Collection;
import java.util.HashMap;
import java.util.HexFormat;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.function.BiConsumer;
import java.util.stream.Stream;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IPath;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.OperationCanceledException;
import org.eclipse.jdt.core.ICompilationUnit;
import org.eclipse.jdt.core.IJavaElement;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.IPackageFragment;
import org.eclipse.jdt.core.IPackageFragmentRoot;
import org.eclipse.jdt.core.JavaModelException;
import org.eclipse.jdt.core.WorkingCopyOwner;
import org.eclipse.jdt.core.compiler.IProblem;
import org.eclipse.jdt.core.dom.AST;
import org.eclipse.jdt.core.dom.ASTParser;
import org.eclipse.jdt.core.dom.ASTRequestor;
import org.eclipse.jdt.core.dom.CompilationUnit;
import org.eclipse.jdt.core.dom.PackageDeclaration;
import org.eclipse.jdt.internal.corext.dom.IASTSharedValues;
import org.eclipse.jdt.internal.corext.refactoring.changes.CreateCompilationUnitChange;
import org.eclipse.jdt.internal.corext.refactoring.changes.CreatePackageChange;
import org.eclipse.jdt.internal.corext.refactoring.changes.MoveCompilationUnitChange;
import org.eclipse.jdt.internal.corext.refactoring.changes.RenamePackageChange;
import org.eclipse.ltk.core.refactoring.Change;
import org.eclipse.ltk.core.refactoring.CompositeChange;
import org.eclipse.ltk.core.refactoring.NullChange;
import org.eclipse.ltk.core.refactoring.TextChange;

/**
 * The files a refactoring changes, each with the text it had and the text it is to have. Nothing is written: what JDT
 * would do is read off its change, and compiled in memory beside the files that use what was refactored
 * ({@link #broken}), so an edit that leaves code that does not compile is known before anyone sees it.
 */
final class RefactoredFiles {
    /** The most text an answer holds, and the most files that use the refactored code that are compiled again. */
    private static final long MOST_TEXT = 32L << 20;
    static final int MOST_AROUND = 2000;

    /** A file changed: the unit it is (the one it becomes, for a file made), the unit it becomes where it moves, and its
     * text before (null for a file made) and after (null for one deleted or one only moved). */
    static final class Changed {
        final ICompilationUnit unit;
        final Path path;
        Path to;
        ICompilationUnit becomes;
        final String before;
        String after;
        boolean deleted;

        Changed(ICompilationUnit unit, Path path, String before) {
            this.unit = unit;
            this.path = path;
            this.before = before;
            this.after = before;
        }
    }

    /** A refactoring that JDT answers with a change this does not know how to carry over. */
    static final class Unknown extends Exception {
        private static final long serialVersionUID = 1;

        Unknown(String message) {
            super(message);
        }
    }

    /** An error: what it says, its file and line, and how that line reads, by which one that only says it in other words is known. */
    record Wrong(String text, String path, int line, String code) {
    }

    /** A file as the answer gives it: its address, where it moves, whether it is made or deleted, the SHA-256 of the text it
     * had, and the text it is to have (null where that stays). */
    record File(String uri, String to, boolean created, boolean deleted, String before, String text) {
    }

    private final Map<Path, Changed> files = new LinkedHashMap<>();
    private long size;

    Collection<Changed> all() {
        return files.values();
    }

    boolean isEmpty() {
        return files.isEmpty();
    }

    void add(Change change, IProgressMonitor monitor) throws CoreException, Unknown {
        if (monitor.isCanceled()) {
            throw new OperationCanceledException();
        }
        switch (change) {
            case null -> {
            }
            case CompositeChange composite -> {
                for (Change child : composite.getChildren()) {
                    add(child, monitor);
                }
            }
            case NullChange nothing -> {
            }
            // A folder is made with the file that is put in it.
            case CreatePackageChange made -> {
            }
            case CreateCompilationUnitChange made -> create(made.getCu(), made.getPreview());
            case MoveCompilationUnitChange moved -> move(moved.getCu(), moved.getDestinationPackage());
            case RenamePackageChange renamed -> rename(renamed);
            case TextChange text -> edit(text, monitor);
            default -> throw new Unknown("The Java language server answered with a change Wayfarer does not make: " + change.getName());
        }
    }

    private void edit(TextChange change, IProgressMonitor monitor) throws CoreException, Unknown {
        if (change.getEdit() == null) {
            return;
        }
        if (!(change.getModifiedElement() instanceof IJavaElement element)
                || !(element.getAncestor(IJavaElement.COMPILATION_UNIT) instanceof ICompilationUnit unit)) {
            throw new Unknown("It changes a file that is not Java: " + change.getName());
        }
        Changed file = of(unit.getPrimary());
        if (!file.after.equals(change.getCurrentContent(monitor))) {
            throw new Unknown(unit.getElementName() + " is changed twice by it");
        }
        file.after = holding(change.getPreviewContent(monitor));
    }

    /** Counts a text that is kept, and gives up once they are more than an answer holds: before the others are worked out. */
    private String holding(String text) throws Unknown {
        size += text.length();
        if (size > MOST_TEXT) {
            throw new Unknown("It changes more than Wayfarer applies at once");
        }
        return text;
    }

    Changed of(ICompilationUnit unit) throws JavaModelException, Unknown {
        Path path = pathOf(unit);
        Changed known = files.get(path);
        if (known == null) {
            files.put(path, known = new Changed(unit, path, holding(unit.getSource())));
        }
        if (known.deleted || known.after == null) {
            throw new Unknown(unit.getElementName() + " is changed and deleted by it");
        }
        return known;
    }

    private void create(ICompilationUnit unit, String text) throws Unknown {
        Path path = folderOf((IPackageFragment) unit.getParent()).resolve(unit.getElementName());
        if (files.containsKey(path) || Files.exists(path)) {
            throw new Unknown(path.getFileName() + " is already in " + path.getParent());
        }
        Changed made = new Changed(unit.getPrimary(), path, null);
        made.after = holding(text);
        files.put(path, made);
    }

    void delete(ICompilationUnit unit) throws JavaModelException, Unknown {
        Changed file = of(unit);
        file.deleted = true;
        file.after = null;
    }

    private void move(ICompilationUnit unit, IPackageFragment to) throws JavaModelException, Unknown {
        Changed file = of(unit.getPrimary());
        file.becomes = to.getCompilationUnit(unit.getElementName());
        file.to = folderOf(to).resolve(unit.getElementName());
        file.after = holding(inPackage(file.after, to.getElementName(), unit.getJavaProject()));
    }

    private void rename(RenamePackageChange change) throws CoreException, Unknown {
        IPackageFragment renamed = (IPackageFragment) change.getModifiedElement();
        IPackageFragmentRoot root = (IPackageFragmentRoot) renamed.getAncestor(IJavaElement.PACKAGE_FRAGMENT_ROOT);
        String old = renamed.getElementName();
        List<IPackageFragment> packages = new ArrayList<>(List.of(renamed));
        if (change.getRenameSubpackages()) {
            for (IJavaElement child : root.getChildren()) {
                if (child instanceof IPackageFragment below && below.getElementName().startsWith(old + ".")) {
                    packages.add(below);
                }
            }
        }
        for (IPackageFragment each : packages) {
            IPackageFragment to = root.getPackageFragment(change.getNewName() + each.getElementName().substring(old.length()));
            Set<String> units = new LinkedHashSet<>();
            for (ICompilationUnit unit : each.getCompilationUnits()) {
                units.add(unit.getElementName());
                move(unit, to);
            }
            Path folder = folderOf(each);
            try (Stream<Path> beside = Files.list(folder)) {
                for (Path other : (Iterable<Path>) beside.filter(Files::isRegularFile).filter(path -> !units.contains(path.getFileName().toString())).sorted()::iterator) {
                    String name = other.getFileName().toString();
                    if (name.endsWith(".kt") || name.endsWith(".java") || name.endsWith(".form") || name.endsWith(".fxml")) {
                        throw new Unknown(name + " is in the package too, and it would be left saying the old one");
                    }
                    Changed moved = new Changed(null, other, null);
                    moved.to = folderOf(to).resolve(name);
                    files.put(other, moved);
                }
            } catch (IOException error) {
                throw new Unknown("The files of " + each.getElementName() + " could not be listed: " + error.getMessage());
            }
        }
    }

    /** The text with another package declared. */
    private static String inPackage(String text, String name, IJavaProject project) throws Unknown {
        if (name.isEmpty()) {
            throw new Unknown("A class in the default package cannot be used from any other, so nothing is moved there");
        }
        ASTParser parser = ASTParser.newParser(IASTSharedValues.SHARED_AST_LEVEL);
        parser.setSource(text.toCharArray());
        parser.setProject(project);
        PackageDeclaration declared = ((CompilationUnit) parser.createAST(null)).getPackage();
        if (declared != null) {
            int start = declared.getName().getStartPosition();
            return text.substring(0, start) + name + text.substring(start + declared.getName().getLength());
        }
        String line = text.contains("\r\n") ? "\r\n" : "\n";
        return "package " + name + ";" + line + line + text;
    }

    static Path pathOf(ICompilationUnit unit) throws Unknown {
        IResource resource = unit.getPrimary().getResource();
        IPath location = resource == null ? null : resource.getLocation();
        if (location == null) {
            throw new Unknown(unit.getElementName() + " is not a file");
        }
        return location.toPath();
    }

    /** A package's folder, which may not be there yet. */
    static Path folderOf(IPackageFragment fragment) throws Unknown {
        IPackageFragmentRoot root = (IPackageFragmentRoot) fragment.getAncestor(IJavaElement.PACKAGE_FRAGMENT_ROOT);
        IResource resource = root.getResource();
        if (resource == null || resource.getLocation() == null) {
            throw new Unknown(fragment.getElementName() + " is not in a source folder");
        }
        Path folder = resource.getLocation().toPath();
        return fragment.getElementName().isEmpty() ? folder : folder.resolve(fragment.getElementName().replace('.', '/'));
    }

    List<File> answer() {
        List<File> answered = new ArrayList<>();
        for (Changed file : files.values()) {
            boolean isSame = file.after != null && file.after.equals(file.before);
            if (isSame && file.to == null) {
                continue;
            }
            String text = isSame ? null : file.after;
            answered.add(new File(uri(file.path), file.to == null ? null : uri(file.to), file.unit != null && file.before == null, file.deleted,
                    file.before == null ? null : hash(file.before), text));
        }
        return answered;
    }

    private static String uri(Path path) {
        URI uri = path.toUri();
        return uri.toString();
    }

    private static String hash(String text) {
        try {
            return HexFormat.of().formatHex(MessageDigest.getInstance("SHA-256").digest(text.getBytes(StandardCharsets.UTF_8)));
        } catch (NoSuchAlgorithmException impossible) {
            throw new IllegalStateException(impossible);
        }
    }

    /** The line that something wrong is at in the text as it was, where lines were taken out of the file and none put in. */
    int lineBefore(Wrong wrong) {
        Changed file = files.get(Path.of(wrong.path));
        if (file == null || file.before == null || file.after == null) {
            return wrong.line;
        }
        String[] before = file.before.split("\\R", -1);
        String[] after = file.after.split("\\R", -1);
        int same = 0;
        while (same < before.length && same < after.length && before[same].equals(after[same])) {
            same++;
        }
        return wrong.line <= same ? wrong.line : wrong.line + before.length - after.length;
    }

    /** What does not compile once the files are changed and did before, in them and in the files around them. */
    List<Wrong> broken(Set<ICompilationUnit> around, BiConsumer<Boolean, CompilationUnit> looked, IProgressMonitor monitor) throws JavaModelException {
        Set<ICompilationUnit> before = new LinkedHashSet<>();
        Set<ICompilationUnit> others = new LinkedHashSet<>(around);
        for (Changed file : files.values()) {
            if (file.unit != null) {
                others.remove(file.unit);
                if (file.before != null) {
                    before.add(file.unit);
                }
            }
        }
        before.addAll(others);
        Map<Path, Map<Integer, List<Wrong>>> had = problems(before, null, ast -> looked.accept(false, ast), monitor);

        WorkingCopyOwner owner = new WorkingCopyOwner() {
        };
        List<ICompilationUnit> copies = new ArrayList<>();
        Map<Path, Path> cameFrom = new HashMap<>();
        try {
            Set<ICompilationUnit> after = new LinkedHashSet<>();
            for (Changed file : files.values()) {
                if (file.unit == null) {
                    continue;
                }
                if (file.deleted || file.to != null) {
                    // It is there until the change is made: with nothing in it, its classes are gone.
                    copy(file.unit, "", owner, copies, monitor);
                }
                if (!file.deleted) {
                    after.add(copy(file.to == null ? file.unit : file.becomes, file.after, owner, copies, monitor));
                    if (file.to != null) {
                        cameFrom.put(file.to, file.path);
                    }
                }
            }
            after.addAll(others);
            List<Wrong> wrong = new ArrayList<>();
            problems(after, owner, ast -> looked.accept(true, ast), monitor).forEach((path, byId) -> byId.forEach((id, now) -> {
                List<Wrong> was = had.getOrDefault(cameFrom.getOrDefault(path, path), Map.of()).getOrDefault(id, List.of());
                // As many as before may still be others: each is one there was only where it says the same, or stands in a line that reads the same.
                List<Wrong> left = new ArrayList<>(was);
                List<Wrong> unlike = now.stream().filter(problem -> !removed(left, old -> old.text.equals(problem.text))).toList();
                unlike.stream().filter(problem -> !removed(left, old -> old.code.equals(problem.code))).forEach(wrong::add);
            }));
            return wrong;
        } finally {
            for (ICompilationUnit copy : copies) {
                try {
                    copy.discardWorkingCopy();
                } catch (JavaModelException | RuntimeException error) {
                    // The others are let go all the same.
                    org.eclipse.jdt.ls.core.internal.JavaLanguageServerPlugin.logException(error);
                }
            }
        }
    }

    private static boolean removed(List<Wrong> from, java.util.function.Predicate<Wrong> which) {
        for (int i = 0; i < from.size(); i++) {
            if (which.test(from.get(i))) {
                from.remove(i);
                return true;
            }
        }
        return false;
    }

    /** A unit with another text, noted among the copies to let go before anything of it can fail or be given up. */
    private static ICompilationUnit copy(ICompilationUnit unit, String text, WorkingCopyOwner owner, List<ICompilationUnit> copies, IProgressMonitor monitor)
            throws JavaModelException {
        if (monitor.isCanceled()) {
            throw new OperationCanceledException();
        }
        ICompilationUnit copy = unit.getWorkingCopy(owner, null);
        copies.add(copy);
        copy.getBuffer().setContents(text);
        copy.makeConsistent(monitor);
        return copy;
    }

    private static Map<Path, Map<Integer, List<Wrong>>> problems(Set<ICompilationUnit> units, WorkingCopyOwner owner,
            java.util.function.Consumer<CompilationUnit> looked, IProgressMonitor monitor) {
        Map<Path, Map<Integer, List<Wrong>>> found = new LinkedHashMap<>();
        Map<IJavaProject, List<ICompilationUnit>> byProject = new LinkedHashMap<>();
        for (ICompilationUnit unit : units) {
            byProject.computeIfAbsent(unit.getJavaProject(), project -> new ArrayList<>()).add(unit);
        }
        byProject.forEach((project, own) -> {
            ASTParser parser = ASTParser.newParser(IASTSharedValues.SHARED_AST_LEVEL);
            parser.setKind(ASTParser.K_COMPILATION_UNIT);
            parser.setProject(project);
            parser.setResolveBindings(true);
            if (owner != null) {
                parser.setWorkingCopyOwner(owner);
            }
            parser.createASTs(own.toArray(ICompilationUnit[]::new), new String[0], new ASTRequestor() {
                @Override
                public void acceptAST(ICompilationUnit source, CompilationUnit ast) {
                    if (monitor.isCanceled()) {
                        throw new OperationCanceledException();
                    }
                    Path path;
                    String text;
                    try {
                        path = folderOf((IPackageFragment) source.getParent()).resolve(source.getElementName());
                        text = ast.getProblems().length == 0 ? "" : source.getSource();
                    } catch (Unknown | JavaModelException error) {
                        return;
                    }
                    for (IProblem problem : ast.getProblems()) {
                        if (problem.isError()) {
                            found.computeIfAbsent(path, file -> new LinkedHashMap<>()).computeIfAbsent(problem.getID(), id -> new ArrayList<>())
                                    .add(new Wrong(problem.getMessage(), path.toString(), problem.getSourceLineNumber(), JavaUsages.textAt(text, Math.max(0, problem.getSourceStart()))));
                        }
                    }
                    looked.accept(ast);
                }
            }, monitor);
        });
        return found;
    }
}
