package wayfarer.jdtls;

import com.google.gson.Gson;
import java.util.ArrayList;
import java.util.Arrays;
import java.util.Collection;
import java.util.Collections;
import java.util.LinkedHashMap;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;
import org.eclipse.core.resources.IContainer;
import org.eclipse.core.resources.IResource;
import org.eclipse.core.resources.ResourcesPlugin;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.NullProgressMonitor;
import org.eclipse.core.runtime.OperationCanceledException;
import org.eclipse.jdt.core.Flags;
import org.eclipse.jdt.core.IClasspathEntry;
import org.eclipse.jdt.core.ICompilationUnit;
import org.eclipse.jdt.core.IField;
import org.eclipse.jdt.core.IJavaElement;
import org.eclipse.jdt.core.IJavaProject;
import org.eclipse.jdt.core.ILocalVariable;
import org.eclipse.jdt.core.IMember;
import org.eclipse.jdt.core.IMethod;
import org.eclipse.jdt.core.IPackageFragment;
import org.eclipse.jdt.core.IPackageFragmentRoot;
import org.eclipse.jdt.core.ISourceRange;
import org.eclipse.jdt.core.IType;
import org.eclipse.jdt.core.ITypeHierarchy;
import org.eclipse.jdt.core.JavaCore;
import org.eclipse.jdt.core.JavaModelException;
import org.eclipse.jdt.core.Signature;
import org.eclipse.jdt.core.dom.ASTParser;
import org.eclipse.jdt.core.dom.AbstractTypeDeclaration;
import org.eclipse.jdt.core.dom.BodyDeclaration;
import org.eclipse.jdt.core.dom.CompilationUnit;
import org.eclipse.jdt.core.dom.FieldDeclaration;
import org.eclipse.jdt.core.dom.IVariableBinding;
import org.eclipse.jdt.core.dom.Javadoc;
import org.eclipse.jdt.core.dom.MethodDeclaration;
import org.eclipse.jdt.core.dom.SingleVariableDeclaration;
import org.eclipse.jdt.core.dom.VariableDeclaration;
import org.eclipse.jdt.core.search.IJavaSearchConstants;
import org.eclipse.jdt.internal.corext.dom.IASTSharedValues;
import org.eclipse.jdt.internal.corext.refactoring.ParameterInfo;
import org.eclipse.jdt.internal.corext.refactoring.RefactoringAvailabilityTesterCore;
import org.eclipse.jdt.internal.corext.refactoring.rename.MethodChecks;
import org.eclipse.jdt.internal.corext.refactoring.rename.RenamePackageProcessor;
import org.eclipse.jdt.internal.corext.refactoring.reorg.IConfirmQuery;
import org.eclipse.jdt.internal.corext.refactoring.reorg.IReorgPolicy.IMovePolicy;
import org.eclipse.jdt.internal.corext.refactoring.reorg.IReorgQueries;
import org.eclipse.jdt.internal.corext.refactoring.reorg.JavaDeleteProcessor;
import org.eclipse.jdt.internal.corext.refactoring.reorg.JavaMoveProcessor;
import org.eclipse.jdt.internal.corext.refactoring.reorg.ReorgDestinationFactory;
import org.eclipse.jdt.internal.corext.refactoring.reorg.ReorgPolicyFactory;
import org.eclipse.jdt.internal.corext.refactoring.structure.ChangeSignatureProcessor;
import org.eclipse.jdt.internal.corext.refactoring.structure.ExtractInterfaceProcessor;
import org.eclipse.jdt.internal.corext.refactoring.structure.MoveInnerToTopRefactoring;
import org.eclipse.jdt.internal.corext.refactoring.structure.MoveInstanceMethodProcessor;
import org.eclipse.jdt.internal.corext.refactoring.structure.MoveStaticMembersProcessor;
import org.eclipse.jdt.internal.corext.refactoring.structure.PullUpRefactoringProcessor;
import org.eclipse.jdt.internal.corext.refactoring.structure.PushDownRefactoringProcessor;
import org.eclipse.jdt.internal.corext.util.JdtFlags;
import org.eclipse.jdt.ls.core.internal.IDelegateCommandHandler;
import org.eclipse.jdt.ls.core.internal.JDTUtils;
import org.eclipse.jdt.ls.core.internal.preferences.PreferenceManager;
import org.eclipse.ltk.core.refactoring.Change;
import org.eclipse.ltk.core.refactoring.Refactoring;
import org.eclipse.ltk.core.refactoring.RefactoringStatus;
import org.eclipse.ltk.core.refactoring.RefactoringStatusEntry;
import org.eclipse.ltk.core.refactoring.participants.DeleteRefactoring;
import org.eclipse.ltk.core.refactoring.participants.MoveRefactoring;
import org.eclipse.ltk.core.refactoring.participants.ProcessorBasedRefactoring;
import org.eclipse.ltk.core.refactoring.participants.RenameRefactoring;

/**
 * The refactorings Wayfarer asks about in a dialog: Change Signature, Move, Safe Delete, Extract Interface, Pull Members Up
 * and Push Members Down. {@link #DESCRIBE} says what is at a place and what can be chosen for it, {@link #CHANGE} what the
 * choice would change ({@link RefactoredFiles}), and {@link #FITTING} which of the six have something to do there. Each is
 * JDT's own refactoring; the server itself offers the first four in part, and says nothing of the conflicts JDT finds.
 *
 * <p>Nothing is changed here. An error of JDT's, or a file that would not compile any more, refuses the change with why.
 */
public final class Refactorings implements IDelegateCommandHandler {
    public static final String DESCRIBE = "wayfarer.refactor.describe";
    public static final String CHANGE = "wayfarer.refactor.change";
    public static final String FITTING = "wayfarer.refactor.fitting";

    static final String SIGNATURE = "changeSignature";
    static final String MOVE = "move";
    static final String DELETE = "safeDelete";
    static final String INTERFACE = "extractInterface";
    static final String UP = "pullMembersUp";
    static final String DOWN = "pushMembersDown";

    /** The most classes offered to move a member to. */
    private static final int MOST_TYPES = 3000;

    /** What is asked: the refactoring, where (a file and an offset in it, or the file or folder itself where that is less than
     * 0), the element a description named, and what was chosen. */
    record Asked(String kind, String uri, int offset, String id, String name, String returnType, String visibility, List<Parameter> parameters,
            List<String> members, List<String> made, String target, String to, boolean replace, boolean below) {
    }

    /** A parameter: which it was of the old ones (-1 for a new one), its type and name, and what every call passes for a new one. */
    record Parameter(int from, String type, String name, String value) {
    }

    /** What a refactoring would work on, or why it cannot. */
    record Described(String problem, String id, String kind, String name, String text, String note, boolean isConstructor, String returnType,
            String visibility, List<String> visibilities, List<Parameter> parameters, List<Choice> members, List<Choice> types, List<Way> ways, String qualified) {
        static Described no(String problem) {
            return new Described(problem, null, null, null, null, null, false, null, null, null, null, null, null, null, null);
        }

        static Described of(IJavaElement element, String note) {
            return new Described(null, element.getHandleIdentifier(), kindOf(element), element.getElementName(), textOf(element), note, false, null, null,
                    null, null, null, null, null, element instanceof IType type ? type.getFullyQualifiedName('.') : element.getElementName());
        }

        Described members(List<Choice> members, List<Choice> types) {
            return new Described(problem, id, kind, name, text, note, isConstructor, returnType, visibility, visibilities, parameters, members, types, ways, qualified);
        }

        Described ways(List<Way> ways) {
            return new Described(problem, id, kind, name, text, note, isConstructor, returnType, visibility, visibilities, parameters, members, types, ways, qualified);
        }
    }

    /** A member or a class to choose: whether it is chosen at first, and whether it can be left abstract. */
    record Choice(String id, String text, String kind, boolean chosen, boolean canBeAbstract) {
    }

    /** One way to move something: to a package, a file of its own, another class, or a parameter's or field's class. */
    record Way(String id, String text, List<Choice> targets, String name) {
    }

    /** What the refactoring found: how serious (info, warning, error), and where. */
    record Problem(String severity, String text, String path, int line) {
    }

    /** What the refactoring would change, or why it is refused; the usages Safe Delete found. */
    record Made(String refused, String title, List<Problem> problems, List<JavaUsages.Usage> usages, List<RefactoredFiles.File> files) {
        static Made no(String refused, List<Problem> problems) {
            return new Made(refused, null, problems, null, null);
        }
    }

    /** Why there is nothing to do, for the person. */
    static final class Refused extends Exception {
        private static final long serialVersionUID = 1;

        Refused(String message) {
            super(message);
        }
    }

    /** What each refactoring sets up of JDT's own between its two checks. */
    private interface Setup {
        void run() throws CoreException, Refused;
    }

    @Override
    public Object executeCommand(String command, List<Object> arguments, IProgressMonitor monitor) throws Exception {
        Gson gson = new Gson();
        Asked asked = gson.fromJson(arguments.get(0) instanceof String text ? text : gson.toJson(arguments.get(0)), Asked.class);
        IProgressMonitor progress = monitor == null ? new NullProgressMonitor() : monitor;
        if (!FITTING.equals(command)) {
            readAgain(progress);
        }
        return switch (command) {
            case DESCRIBE -> describe(asked, progress);
            case CHANGE -> change(asked, progress);
            case FITTING -> fitting(asked, progress);
            default -> throw new UnsupportedOperationException(command);
        };
    }

    /** Has the server see what was written to the source folders without its being told yet: it would not read such a file, or leave out a use that is in it. */
    private static void readAgain(IProgressMonitor monitor) throws CoreException {
        Set<IResource> folders = new LinkedHashSet<>();
        for (IJavaProject project : JavaCore.create(ResourcesPlugin.getWorkspace().getRoot()).getJavaProjects()) {
            for (IClasspathEntry entry : project.getRawClasspath()) {
                IResource folder = entry.getEntryKind() == IClasspathEntry.CPE_SOURCE ? ResourcesPlugin.getWorkspace().getRoot().findMember(entry.getPath()) : null;
                if (folder != null && folders.add(folder)) {
                    folder.refreshLocal(IResource.DEPTH_INFINITE, monitor);
                }
            }
        }
    }

    private static Map<String, String> fitting(Asked asked, IProgressMonitor monitor) {
        Map<String, String> whyNot = new LinkedHashMap<>();
        for (String kind : List.of(SIGNATURE, MOVE, DELETE, INTERFACE, UP, DOWN)) {
            Described described = describe(new Asked(kind, asked.uri, asked.offset, null, null, null, null, null, null, null, null, null, false, false), monitor);
            whyNot.put(kind, described.problem == null ? "" : described.problem);
        }
        return whyNot;
    }

    private static Described describe(Asked asked, IProgressMonitor monitor) {
        try {
            IJavaElement element = subject(asked);
            return switch (asked.kind) {
                case SIGNATURE -> describeSignature((IMethod) element, monitor);
                case MOVE -> describeMove(element, monitor);
                case DELETE -> Described.of(element, element instanceof IType type && isWholeFile(type) ? "Its file is deleted with it." : null);
                case INTERFACE -> describeInterface((IType) element);
                case UP -> describeHierarchy((IType) element, asked, true, monitor);
                case DOWN -> describeHierarchy((IType) element, asked, false, monitor);
                default -> Described.no("Wayfarer has no such refactoring: " + asked.kind);
            };
        } catch (Refused refused) {
            return Described.no(refused.getMessage());
        } catch (OperationCanceledException given) {
            throw given;
        } catch (CoreException | RuntimeException error) {
            org.eclipse.jdt.ls.core.internal.JavaLanguageServerPlugin.logException(error);
            return Described.no("The Java language server could not look at it: " + sayOf(error));
        }
    }

    // ---- What is at the caret ----------------------------------------------------------------------

    /** The element the refactoring is of, or why there is none. */
    private static IJavaElement subject(Asked asked) throws CoreException, Refused {
        if (asked.id != null) {
            IJavaElement known = JavaCore.create(asked.id);
            if (known == null || !known.exists()) {
                throw new Refused("It is not there any more as it was: ask again");
            }
            return known;
        }
        ICompilationUnit unit = JDTUtils.resolveCompilationUnit(asked.uri);
        if (unit == null) {
            if (MOVE.equals(asked.kind) && packageAt(asked.uri) instanceof IPackageFragment fragment) {
                return fragment;
            }
            throw new Refused("The Java language server does not have this file in a project");
        }
        if (unit.getJavaProject() == null || !unit.getJavaProject().isOnClasspath(unit)) {
            throw new Refused(unit.getElementName() + " is not in a source folder of the project");
        }
        IJavaElement at = null;
        boolean isNamed = false;
        if (asked.offset < 0) {
            at = unit.findPrimaryType();
            isNamed = true;
        } else {
            IJavaElement[] named = unit.codeSelect(asked.offset, 0);
            if (named.length > 0) {
                at = named[0];
                isNamed = true;
            } else {
                at = unit.getElementAt(asked.offset);
            }
        }
        if (at instanceof IMember member && member.isBinary()) {
            if (!SIGNATURE.equals(asked.kind) && !DELETE.equals(asked.kind)) {
                at = unit.getElementAt(asked.offset);
                isNamed = false;
            } else {
                throw new Refused(at.getElementName() + " is of a library, which cannot be changed");
            }
        }
        return switch (asked.kind) {
            case SIGNATURE -> method(at);
            case MOVE -> moved(at, isNamed, unit, asked.offset);
            case DELETE -> deleted(at, isNamed);
            default -> type(at, unit, asked);
        };
    }

    private static IPackageFragment packageAt(String uri) {
        try {
            for (IContainer folder : ResourcesPlugin.getWorkspace().getRoot().findContainersForLocationURI(java.net.URI.create(uri))) {
                if (JavaCore.create(folder) instanceof IPackageFragment fragment && fragment.exists() && fragment.getKind() == IPackageFragmentRoot.K_SOURCE) {
                    return fragment;
                }
            }
        } catch (IllegalArgumentException | JavaModelException error) {
            return null;
        }
        return null;
    }

    private static IMethod method(IJavaElement at) throws JavaModelException, Refused {
        IJavaElement element = at instanceof ILocalVariable local && local.isParameter() ? local.getDeclaringMember() : at;
        IMethod method = element == null ? null : (IMethod) element.getAncestor(IJavaElement.METHOD);
        if (method == null) {
            throw new Refused("Put the caret in a method or constructor, or on a call of one, to change its signature");
        }
        if (method.getDeclaringType().isAnnotation()) {
            throw new Refused("Change Signature does not work on the members of an annotation");
        }
        if (!method.exists() || !RefactoringAvailabilityTesterCore.isChangeSignatureAvailable(method)) {
            throw new Refused("The signature of " + method.getElementName() + " cannot be changed: it is a record's, an enum's or a lambda's");
        }
        return method;
    }

    private static IJavaElement deleted(IJavaElement at, boolean isNamed) throws JavaModelException, Refused {
        if (at instanceof ILocalVariable local) {
            throw new Refused(local.isParameter() ? "Safe Delete leaves a parameter to Change Signature, which removes it from every call too"
                    : "Safe Delete works on classes, methods and fields: remove a local variable where it stands");
        }
        if (!isNamed || !(at instanceof IMember member) || at instanceof org.eclipse.jdt.core.IInitializer) {
            throw new Refused("Put the caret on the name of a class, method or field to delete it");
        }
        if (member instanceof IField field && field.isRecordComponent()) {
            throw new Refused("A record's component is a parameter of every call of its constructor: Safe Delete does not work on one");
        }
        if (member instanceof IMethod method && method.getDeclaringType().isRecord() && RefactoringAvailabilityTesterCore.isCanonicalConstructor(method)) {
            throw new Refused("A record's canonical constructor is there with its components");
        }
        if (member instanceof IType type && (type.isAnonymous() || type.isLambda())) {
            throw new Refused("A class without a name is deleted where it stands");
        }
        if (!member.exists()) {
            throw new Refused(member.getElementName() + " is not written in the source: it is generated");
        }
        return member;
    }

    /** The class at the caret where its own name is there, else the one the caret is in. */
    private static IType type(IJavaElement at, ICompilationUnit unit, Asked asked) throws JavaModelException, Refused {
        IJavaElement around = asked.offset < 0 ? at : unit.getElementAt(asked.offset);
        IType type = around == null ? null : (IType) around.getAncestor(IJavaElement.TYPE);
        while (type != null && (type.isAnonymous() || type.isLambda())) {
            type = type.getDeclaringType() != null ? type.getDeclaringType() : (IType) type.getParent().getAncestor(IJavaElement.TYPE);
        }
        if (type == null) {
            throw new Refused("Put the caret in a class");
        }
        if (type.isAnnotation()) {
            throw new Refused(type.getElementName() + " is an annotation");
        }
        return type;
    }

    private static IJavaElement moved(IJavaElement at, boolean isNamed, ICompilationUnit unit, int offset) throws JavaModelException, Refused {
        if (at instanceof IPackageFragment || at instanceof org.eclipse.jdt.core.IPackageDeclaration) {
            return unit.getParent();
        }
        IJavaElement here = offset < 0 ? at : unit.getElementAt(offset);
        if (!isNamed || !(at instanceof IMember member) || !(at.equals(here) && isOnName(member, offset))) {
            throw new Refused("Put the caret on the name of the class, method, field or package to move, where it is declared");
        }
        return member;
    }

    private static boolean isOnName(IMember member, int offset) throws JavaModelException {
        ISourceRange name = member.getNameRange();
        return offset < 0 || name != null && offset >= name.getOffset() && offset <= name.getOffset() + name.getLength();
    }

    // ---- What can be chosen ------------------------------------------------------------------------

    private static Described describeSignature(IMethod asked, IProgressMonitor monitor) throws CoreException, Refused {
        IMethod method = topmost(asked, monitor);
        ChangeSignatureProcessor processor = new ChangeSignatureProcessor(method);
        refuse(processor.checkInitialConditions(monitor), "The signature of " + textOf(method) + " cannot be changed");
        List<Parameter> parameters = new ArrayList<>();
        for (ParameterInfo info : processor.getParameterInfos()) {
            parameters.add(new Parameter(info.getOldIndex(), info.getOldTypeName(), info.getOldName(), null));
        }
        List<String> visibilities = new ArrayList<>();
        for (int visibility : processor.getAvailableVisibilities()) {
            visibilities.add(visibilityOf(visibility));
        }
        boolean isConstructor = method.isConstructor();
        String note = method.equals(asked) ? null
                : "It overrides " + method.getDeclaringType().getElementName() + "." + method.getElementName() + ": that method and every other that overrides it change with it.";
        return new Described(null, method.getHandleIdentifier(), kindOf(method), method.getElementName(), textOf(method), note, isConstructor,
                isConstructor ? null : processor.getReturnTypeString(), visibilityOf(processor.getVisibility()), visibilities, parameters, null, null, null, method.getElementName());
    }

    /** The method the family of this one starts at, whose signature is every other's too. */
    private static IMethod topmost(IMethod method, IProgressMonitor monitor) throws JavaModelException, Refused {
        if (method.isConstructor() || !MethodChecks.isVirtual(method)) {
            return method;
        }
        IMethod top = MethodChecks.getTopmostMethod(method, null, monitor);
        if (top == null) {
            return method;
        }
        if (top.isBinary() || top.isReadOnly()) {
            throw new Refused(textOf(method) + " overrides " + textOf(top) + " of a library, whose signature it has to keep");
        }
        return top;
    }

    private static String visibilityOf(int visibility) {
        String said = JdtFlags.getVisibilityString(visibility);
        return said == null || said.isBlank() ? "package-private" : said;
    }

    private static Described describeInterface(IType type) throws CoreException, Refused {
        if (!RefactoringAvailabilityTesterCore.isExtractInterfaceAvailable(type) || type.isLocal()) {
            throw new Refused("An interface cannot be extracted from " + type.getElementName());
        }
        ExtractInterfaceProcessor processor = new ExtractInterfaceProcessor(type, PreferenceManager.getCodeGenerationSettings(type.getCompilationUnit()));
        List<Choice> members = new ArrayList<>();
        for (IMember member : processor.getExtractableMembers()) {
            members.add(choice(member, true));
        }
        if (members.isEmpty()) {
            throw new Refused(type.getElementName() + " has no public method or constant for an interface to have");
        }
        return Described.of(type, null).members(members, null);
    }

    private static Described describeHierarchy(IType type, Asked asked, boolean up, IProgressMonitor monitor) throws CoreException, Refused {
        List<Choice> types = new ArrayList<>();
        IMember[] own = up ? RefactoringAvailabilityTesterCore.getPullUpMembers(type) : RefactoringAvailabilityTesterCore.getPushDownMembers(type);
        if (up) {
            PullUpRefactoringProcessor processor = new PullUpRefactoringProcessor(own.length == 0 ? new IMember[] {type} : own, settings(type));
            for (IType candidate : own.length == 0 ? new IType[0] : processor.getCandidateTypes(new RefactoringStatus(), monitor)) {
                types.add(new Choice(candidate.getHandleIdentifier(), candidate.getFullyQualifiedName('.'), candidate.isInterface() ? "interface" : "class", false, false));
            }
            if (own.length > 0 && types.isEmpty()) {
                throw new Refused(type.getElementName() + " extends no class and implements no interface of the project to pull members up to");
            }
        } else {
            ITypeHierarchy hierarchy = type.newTypeHierarchy(monitor);
            for (IType subclass : type.isInterface() ? hierarchy.getSubtypes(type) : hierarchy.getSubclasses(type)) {
                types.add(new Choice(subclass.getHandleIdentifier(), subclass.isAnonymous() ? textOf(subclass) : subclass.getFullyQualifiedName('.'), "class", true, false));
            }
            if (types.isEmpty()) {
                throw new Refused("No class of the project extends " + type.getElementName() + " to push members down to");
            }
            if (type.isInterface()) {
                throw new Refused("Members are pushed down from a class: " + type.getElementName() + " is an interface");
            }
        }
        if (own.length == 0) {
            throw new Refused(type.getElementName() + " has no members to " + (up ? "pull up" : "push down"));
        }
        IJavaElement caret = asked.offset < 0 || asked.uri == null ? null : JDTUtils.resolveCompilationUnit(asked.uri).getElementAt(asked.offset);
        List<Choice> members = new ArrayList<>();
        for (IMember member : own) {
            members.add(choice(member, member.equals(caret)));
        }
        return Described.of(type, null).members(members, types);
    }

    private static Described describeMove(IJavaElement element, IProgressMonitor monitor) throws CoreException, Refused {
        List<Way> ways = new ArrayList<>();
        String note = null;
        if (element instanceof IPackageFragment fragment) {
            if (fragment.isDefaultPackage()) {
                throw new Refused("The default package has no name to change");
            }
            ways.add(new Way("package", "To another package name", null, fragment.getElementName()));
        } else if (element instanceof IType type && type.getDeclaringType() == null && !type.isLocal()) {
            if (type.getCompilationUnit().getTypes().length > 1) {
                note = "Every class of " + type.getCompilationUnit().getElementName() + " moves with it.";
            }
            ways.add(new Way("folder", "To another package", packages(type), null));
        } else if (element instanceof IType type) {
            if (type.isLocal()) {
                throw new Refused("A class inside a method is not moved");
            }
            if (RefactoringAvailabilityTesterCore.isMoveInnerAvailable(type)) {
                MoveInnerToTopRefactoring refactoring = new MoveInnerToTopRefactoring(type, settings(type));
                refactoring.checkInitialConditions(monitor);
                ways.add(new Way("file", "To a file of its own", null,
                        refactoring.isCreatingInstanceFieldPossible() && refactoring.isCreatingInstanceFieldMandatory() ? refactoring.getEnclosingInstanceName() : null));
            }
            if (RefactoringAvailabilityTesterCore.isMoveStaticAvailable(type)) {
                ways.add(new Way("class", "To another class", types(type, type, monitor), null));
            }
        } else if (element instanceof IMember member && !(member instanceof IMethod method && method.isConstructor())) {
            if (RefactoringAvailabilityTesterCore.isMoveStaticAvailable(member)) {
                ways.add(new Way("class", "To another class", types(member, member.getDeclaringType(), monitor), null));
            } else if (member instanceof IMethod method && RefactoringAvailabilityTesterCore.isMoveMethodAvailable(method)) {
                MoveInstanceMethodProcessor processor = new MoveInstanceMethodProcessor(method, settings(member));
                RefactoringStatus status = processor.checkInitialConditions(monitor);
                if (processor.getPossibleTargets().length == 0) {
                    throw new Refused(textOf(method) + " has nowhere to move to: none of its parameters and of the fields of " + method.getDeclaringType().getElementName() + " is of a class of the project");
                }
                refuse(status, textOf(method) + " cannot be moved");
                List<Choice> targets = new ArrayList<>();
                for (IVariableBinding target : processor.getPossibleTargets()) {
                    targets.add(new Choice(target.getKey(), target.getType().getName() + " " + target.getName(), target.isField() ? "field" : "parameter", false, false));
                }
                if (!targets.isEmpty()) {
                    ways.add(new Way("target", "To the class of a parameter or field", targets, null));
                }
            } else if (member instanceof IField) {
                throw new Refused("Only a static field is moved to another class: each object has its own " + member.getElementName());
            }
        }
        if (ways.isEmpty()) {
            throw new Refused(textOf(element) + " has nowhere to move to: a method moves to the class of a parameter or field of the project, a static member to any class");
        }
        return Described.of(element, note).ways(ways);
    }

    private static List<Choice> packages(IType type) throws JavaModelException {
        IPackageFragment own = type.getPackageFragment();
        IPackageFragmentRoot root = (IPackageFragmentRoot) own.getAncestor(IJavaElement.PACKAGE_FRAGMENT_ROOT);
        List<Choice> packages = new ArrayList<>();
        for (IJavaElement child : root.getChildren()) {
            if (child instanceof IPackageFragment fragment && !fragment.isDefaultPackage() && !fragment.equals(own)) {
                packages.add(new Choice(fragment.getHandleIdentifier(), fragment.getElementName(), "package", false, false));
            }
        }
        packages.sort((a, b) -> a.text.compareTo(b.text));
        return packages;
    }

    private static boolean isIn(IJavaElement inner, IJavaElement outer) {
        for (IJavaElement each = inner; each != null; each = each.getParent()) {
            if (each.equals(outer)) {
                return true;
            }
        }
        return false;
    }

    /** The classes of the project that a static member of this one could be moved to: not where it is, nor into itself. */
    private static List<Choice> types(IMember moved, IType from, IProgressMonitor monitor) throws JavaModelException {
        List<Choice> types = new ArrayList<>();
        for (IPackageFragmentRoot root : from.getJavaProject().getPackageFragmentRoots()) {
            if (root.getKind() != IPackageFragmentRoot.K_SOURCE || root.getRawClasspathEntry().getEntryKind() != IClasspathEntry.CPE_SOURCE) {
                continue;
            }
            for (IJavaElement child : root.getChildren()) {
                for (ICompilationUnit unit : ((IPackageFragment) child).getCompilationUnits()) {
                    if (monitor.isCanceled()) {
                        throw new OperationCanceledException();
                    }
                    for (IType type : unit.getAllTypes()) {
                        if (types.size() < MOST_TYPES && !type.equals(from) && !type.equals(moved.getDeclaringType()) && !isIn(type, moved) && !type.isAnnotation() && !type.isLocal()) {
                            types.add(new Choice(type.getHandleIdentifier(), type.getFullyQualifiedName('.'), kindOf(type), false, false));
                        }
                    }
                }
            }
        }
        types.sort((a, b) -> a.text.compareTo(b.text));
        return types;
    }

    // ---- What it would change ----------------------------------------------------------------------

    private static Made change(Asked asked, IProgressMonitor monitor) {
        List<Problem> problems = new ArrayList<>();
        try {
            IJavaElement element = subject(asked);
            return switch (asked.kind) {
                case SIGNATURE -> changeSignature((IMethod) element, asked, problems, monitor);
                case MOVE -> move(element, asked, problems, monitor);
                case DELETE -> delete((IMember) element, asked, problems, monitor);
                case INTERFACE -> extractInterface((IType) element, asked, problems, monitor);
                case UP -> pullUp((IType) element, asked, problems, monitor);
                case DOWN -> pushDown((IType) element, asked, problems, monitor);
                default -> Made.no("Wayfarer has no such refactoring: " + asked.kind, problems);
            };
        } catch (Refused | RefactoredFiles.Unknown refused) {
            return Made.no(refused.getMessage(), problems);
        } catch (OperationCanceledException given) {
            throw given;
        } catch (CoreException | RuntimeException error) {
            org.eclipse.jdt.ls.core.internal.JavaLanguageServerPlugin.logException(error);
            return Made.no("The Java language server could not work it out: " + sayOf(error), problems);
        }
    }

    private static Made changeSignature(IMethod method, Asked asked, List<Problem> problems, IProgressMonitor monitor)
            throws CoreException, Refused, RefactoredFiles.Unknown {
        ChangeSignatureProcessor processor = new ChangeSignatureProcessor(method);
        SignatureCalls calls = SignatureCalls.of(method, asked, monitor);
        ProcessorBasedRefactoring refactoring = new ProcessorBasedRefactoring(processor);
        Change change = made(refactoring, () -> {
            if (processor.canChangeNameAndReturnType()) {
                processor.setNewMethodName(asked.name);
                processor.setNewReturnTypeName(asked.returnType);
            }
            processor.setVisibility(JdtFlags.getVisibilityCode("package-private".equals(asked.visibility) ? "" : asked.visibility));
            processor.setDelegateUpdating(false);
            List<ParameterInfo> infos = processor.getParameterInfos();
            List<ParameterInfo> wanted = new ArrayList<>();
            for (Parameter parameter : asked.parameters) {
                if (parameter.from < 0) {
                    wanted.add(ParameterInfo.createInfoForAddedParameter(parameter.type, parameter.name, parameter.value));
                    continue;
                }
                ParameterInfo info = infos.stream().filter(each -> each.getOldIndex() == parameter.from).findFirst()
                        .orElseThrow(() -> new Refused("Its parameters are not what they were: ask again"));
                info.setNewTypeName(parameter.type);
                info.setNewName(parameter.name);
                wanted.add(info);
            }
            infos.removeAll(wanted);
            infos.forEach(ParameterInfo::markAsDeleted);
            infos.addAll(wanted);
            if (processor.isSignatureSameAsInitial()) {
                throw new Refused("The signature is as it was");
            }
        }, problems, monitor);
        Set<ICompilationUnit> around = JavaUsages.around(List.of(method, method.getDeclaringType()), IJavaSearchConstants.ALL_OCCURRENCES, monitor);
        return checked("Change signature of " + textOf(method), change, around, calls, problems, monitor);
    }

    private static Made extractInterface(IType type, Asked asked, List<Problem> problems, IProgressMonitor monitor)
            throws CoreException, Refused, RefactoredFiles.Unknown {
        ExtractInterfaceProcessor processor = new ExtractInterfaceProcessor(type, PreferenceManager.getCodeGenerationSettings(type.getCompilationUnit()));
        Change change = made(new ProcessorBasedRefactoring(processor), () -> {
            processor.setTypeName(asked.name);
            refuse(processor.checkTypeName(asked.name), "The interface cannot be called " + asked.name);
            processor.setExtractedMembers(chosen(processor.getExtractableMembers(), asked.members));
            processor.setReplace(asked.replace);
            processor.setAnnotations(true);
            // JDT's comments put "(non-Javadoc)" over the ones the class has.
            processor.setComments(false);
        }, problems, monitor);
        Set<ICompilationUnit> around = JavaUsages.around(List.of(type), IJavaSearchConstants.REFERENCES, monitor);
        return checked("Extract interface " + asked.name + " from " + type.getElementName(), change, around, null, problems, monitor);
    }

    private static Made pullUp(IType type, Asked asked, List<Problem> problems, IProgressMonitor monitor)
            throws CoreException, Refused, RefactoredFiles.Unknown {
        IMember[] members = chosen(RefactoringAvailabilityTesterCore.getPullUpMembers(type), asked.members);
        PullUpRefactoringProcessor processor = new PullUpRefactoringProcessor(members, settings(type));
        IType target = Arrays.stream(processor.getCandidateTypes(new RefactoringStatus(), monitor)).filter(each -> each.getHandleIdentifier().equals(asked.target))
                .findFirst().orElseThrow(() -> new Refused("The class to pull up to is not there any more: ask again"));
        List<String> made = asked.made == null ? List.of() : asked.made;
        List<IMember> moved = new ArrayList<>();
        List<IMethod> declared = new ArrayList<>();
        for (IMember member : members) {
            // An interface declares a method that stays where it is implemented; a class may be asked to.
            if (member instanceof IMethod method && !Flags.isStatic(method.getFlags()) && !Flags.isAbstract(method.getFlags())
                    && (target.isInterface() || made.contains(member.getHandleIdentifier()))) {
                if (Flags.isPrivate(method.getFlags())) {
                    throw new Refused(textOf(method) + " is private: nothing outside " + type.getElementName() + " could implement it");
                }
                declared.add(method);
            } else {
                moved.add(member);
            }
        }
        Change change = made(new ProcessorBasedRefactoring(processor), () -> {
            processor.setDestinationType(target);
            processor.setMembersToMove(moved.toArray(IMember[]::new));
            processor.setAbstractMethods(declared.toArray(IMethod[]::new));
            processor.setDeletedMethods(moved.stream().filter(IMethod.class::isInstance).toArray(IMethod[]::new));
            // A stub that returns null compiles and does the wrong thing: another subclass without the method is said instead.
            processor.setCreateMethodStubs(false);
        }, problems, monitor);
        return checked("Pull members of " + type.getElementName() + " up to " + target.getElementName(), change, hierarchyAround(target, type, members, monitor), null, problems, monitor);
    }

    private static Made pushDown(IType type, Asked asked, List<Problem> problems, IProgressMonitor monitor)
            throws CoreException, Refused, RefactoredFiles.Unknown {
        IMember[] members = chosen(RefactoringAvailabilityTesterCore.getPushDownMembers(type), asked.members);
        PushDownRefactoringProcessor processor = new PushDownRefactoringProcessor(members);
        List<String> made = asked.made == null ? List.of() : asked.made;
        Change change = made(new ProcessorBasedRefactoring(processor), () -> {
            for (PushDownRefactoringProcessor.MemberActionInfo info : processor.getMemberActionInfos()) {
                if (made.contains(info.getMember().getHandleIdentifier()) && info.isActive()) {
                    info.setAction(PushDownRefactoringProcessor.MemberActionInfo.PUSH_ABSTRACT_ACTION);
                }
            }
        }, problems, monitor);
        return checked("Push members of " + type.getElementName() + " down", change, hierarchyAround(type, type, members, monitor), null, problems, monitor);
    }

    private static Set<ICompilationUnit> hierarchyAround(IType top, IType type, IMember[] members, IProgressMonitor monitor) throws CoreException, Refused {
        List<IJavaElement> near = new ArrayList<>(List.of(members));
        near.add(type);
        near.add(top);
        Set<ICompilationUnit> around = new LinkedHashSet<>();
        for (IType below : top.newTypeHierarchy(monitor).getAllSubtypes(top)) {
            if (around.size() > RefactoredFiles.MOST_AROUND) {
                throw new Refused("More than " + RefactoredFiles.MOST_AROUND + " classes extend it, too many to compile with the change and see that they stay right");
            }
            if (below.getCompilationUnit() != null) {
                around.add(below.getCompilationUnit().getPrimary());
            }
        }
        around.addAll(JavaUsages.around(near, IJavaSearchConstants.REFERENCES, monitor));
        return around;
    }

    private static Made delete(IMember member, Asked asked, List<Problem> problems, IProgressMonitor monitor) throws CoreException, Refused, RefactoredFiles.Unknown {
        List<JavaUsages.Usage> usages = JavaUsages.of(member, problems, monitor);
        RefactoredFiles files = new RefactoredFiles();
        if (member instanceof IType type && isWholeFile(type)) {
            files.delete(type.getCompilationUnit());
        } else {
            JavaDeleteProcessor processor = new JavaDeleteProcessor(new Object[] {member});
            processor.setQueries(new Answers());
            processor.setSuggestGetterSetterDeletion(false);
            files.add(made(new DeleteRefactoring(processor), () -> {
            }, problems, monitor), monitor);
        }
        if (files.isEmpty()) {
            throw new Refused("There is nothing of " + textOf(member) + " to delete");
        }
        JavaUsages.effects(member, problems);
        Set<ICompilationUnit> around = JavaUsages.around(List.of(member, member.getDeclaringType() == null ? member : member.getDeclaringType()), IJavaSearchConstants.REFERENCES, monitor);
        // What would not compile and names no usage (a class left without a method it has to have) is as good as one.
        for (RefactoredFiles.Wrong wrong : files.broken(around, (after, ast) -> {
        }, monitor)) {
            int line = files.lineBefore(wrong);
            if (usages.stream().noneMatch(usage -> usage.line() == line && usage.path().equals(wrong.path()))) {
                usages.add(new JavaUsages.Usage(wrong.path(), line, wrong.text(), "error"));
            }
        }
        return new Made(null, "Delete " + textOf(member), problems, usages, files.answer());
    }

    private static Made move(IJavaElement element, Asked asked, List<Problem> problems, IProgressMonitor monitor) throws CoreException, Refused, RefactoredFiles.Unknown {
        if (element instanceof IPackageFragment fragment) {
            return movePackage(fragment, asked, problems, monitor);
        }
        IMember member = (IMember) element;
        List<IJavaElement> near = new ArrayList<>(List.of(member));
        if (member.getDeclaringType() != null) {
            near.add(member.getDeclaringType());
        }
        Change change;
        String title;
        switch (asked.to) {
            case "folder" -> {
                if (!(JavaCore.create(asked.target) instanceof IPackageFragment to) || !to.exists()) {
                    throw new Refused("The package is not there any more: ask again");
                }
                ICompilationUnit unit = member.getCompilationUnit();
                String form = unit.getElementName().replaceFirst("\\.java$", ".form");
                if (java.nio.file.Files.exists(RefactoredFiles.pathOf(unit).resolveSibling(form))) {
                    throw new Refused(form + " is the form of " + unit.getElementName() + ", which it names by its package: it would be left behind");
                }
                near.addAll(List.of(unit.getTypes()));
                IMovePolicy policy = ReorgPolicyFactory.createMovePolicy(new org.eclipse.core.resources.IResource[0], new IJavaElement[] {unit});
                if (!policy.canEnable()) {
                    throw new Refused(unit.getElementName() + " cannot be moved");
                }
                JavaMoveProcessor processor = new JavaMoveProcessor(policy);
                refuse(processor.setDestination(ReorgDestinationFactory.createDestination(to)), unit.getElementName() + " cannot be moved to " + to.getElementName());
                change = made(new MoveRefactoring(processor), () -> {
                    processor.setUpdateReferences(true);
                    processor.setReorgQueries(new Answers());
                }, problems, monitor);
                title = "Move " + textOf(member) + " to " + to.getElementName();
            }
            case "file" -> {
                MoveInnerToTopRefactoring refactoring = new MoveInnerToTopRefactoring((IType) member, settings(member));
                change = made(refactoring, () -> {
                    if (asked.name != null && refactoring.isCreatingInstanceFieldPossible() && refactoring.isCreatingInstanceFieldMandatory()) {
                        refactoring.setEnclosingInstanceName(asked.name);
                        refuse(refactoring.checkEnclosingInstanceName(asked.name), "The outer object cannot be called " + asked.name);
                    }
                }, problems, monitor);
                title = "Move " + textOf(member) + " to a file of its own";
            }
            case "class" -> {
                if (!(JavaCore.create(asked.target) instanceof IType to) || !to.exists()) {
                    throw new Refused("The class is not there any more: ask again");
                }
                near.add(to);
                MoveStaticMembersProcessor processor = new MoveStaticMembersProcessor(new IMember[] {member}, settings(member));
                change = made(new MoveRefactoring(processor), () -> {
                    processor.setDestinationTypeFullyQualifiedName(to.getFullyQualifiedName('.'));
                    if (!to.equals(processor.getDestinationType())) {
                        throw new Refused("Another class is called " + to.getFullyQualifiedName('.') + " too: which one is meant is not known");
                    }
                    processor.setDelegateUpdating(false);
                }, problems, monitor);
                title = "Move " + textOf(member) + " to " + to.getElementName();
            }
            case "target" -> {
                MoveInstanceMethodProcessor processor = new MoveInstanceMethodProcessor((IMethod) member, settings(member));
                String[] name = new String[1];
                change = made(new MoveRefactoring(processor), () -> {
                    IVariableBinding target = Arrays.stream(processor.getPossibleTargets()).filter(each -> each.getKey().equals(asked.target)).findFirst()
                            .orElseThrow(() -> new Refused("The parameter or field is not there any more: ask again"));
                    name[0] = target.getType().getName();
                    if (target.getType().getErasure().getJavaElement() instanceof IType to) {
                        near.add(to);
                    }
                    processor.setTarget(target);
                    processor.setInlineDelegator(true);
                    processor.setRemoveDelegator(true);
                    processor.setDeprecateDelegates(false);
                }, problems, monitor);
                title = "Move " + textOf(member) + " to " + name[0];
            }
            default -> throw new Refused("Wayfarer does not move anything " + asked.to);
        }
        Made made = checked(title, change, JavaUsages.around(near, IJavaSearchConstants.REFERENCES, monitor), null, problems, monitor);
        return "file".equals(asked.to) && asked.name != null && made.files != null ? withoutEmptyComments(made, asked.name, element.getJavaProject()) : made;
    }

    /** Takes out the comments that JDT's templates put over the field and the constructor of the outer object and that say nothing: those of just these two, and nothing else that looks
     * like one, as in a text block. */
    private static Made withoutEmptyComments(Made made, String outer, IJavaProject project) {
        return new Made(made.refused, made.title, made.problems, made.usages, made.files.stream().map(file -> !file.created() || file.text() == null ? file
                : new RefactoredFiles.File(file.uri(), file.to(), true, file.deleted(), file.before(), withoutEmptyComments(file.text(), outer, project))).toList());
    }

    private static String withoutEmptyComments(String text, String outer, IJavaProject project) {
        ASTParser parser = ASTParser.newParser(IASTSharedValues.SHARED_AST_LEVEL);
        parser.setSource(text.toCharArray());
        parser.setProject(project);
        if (!(((CompilationUnit) parser.createAST(null)).types().stream().findFirst().orElse(null) instanceof AbstractTypeDeclaration type)) {
            return text;
        }
        // JDT names the constructor's parameter by itself: it is the one of the field's type.
        String of = null;
        for (Object member : type.bodyDeclarations()) {
            if (member instanceof FieldDeclaration field && field.fragments().stream().anyMatch(one -> ((VariableDeclaration) one).getName().getIdentifier().equals(outer))) {
                of = field.getType().toString();
            }
        }
        String left = text;
        for (Object member : type.bodyDeclarations().reversed()) {
            String parameter = null;
            if (member instanceof MethodDeclaration method && method.isConstructor()) {
                for (Object one : method.parameters()) {
                    if (one instanceof SingleVariableDeclaration declared && declared.getType().toString().equals(of)) {
                        parameter = declared.getName().getIdentifier();
                    }
                }
            } else if (member instanceof FieldDeclaration field && field.fragments().stream().anyMatch(one -> ((VariableDeclaration) one).getName().getIdentifier().equals(outer))) {
                parameter = outer;
            }
            Javadoc says = ((BodyDeclaration) member).getJavadoc();
            if (parameter == null || says == null || !text.substring(says.getStartPosition(), says.getStartPosition() + says.getLength())
                    .matches("/\\*\\*[\\s*]*(@param\\s+" + java.util.regex.Pattern.quote(parameter) + "[\\s*]*)?\\*/")) {
                continue;
            }
            int end = says.getStartPosition() + says.getLength();
            while (end < text.length() && Character.isWhitespace(text.charAt(end))) {
                end++;
            }
            left = left.substring(0, says.getStartPosition()) + left.substring(end);
        }
        return left;
    }

    private static Made movePackage(IPackageFragment fragment, Asked asked, List<Problem> problems, IProgressMonitor monitor) throws CoreException, Refused, RefactoredFiles.Unknown {
        if (asked.name.equals(fragment.getElementName())) {
            throw new Refused("The package is called that already");
        }
        RenamePackageProcessor processor = new RenamePackageProcessor(fragment);
        Change change = made(new RenameRefactoring(processor), () -> {
            processor.setNewElementName(asked.name);
            refuse(processor.checkNewElementName(asked.name), "The package cannot be called " + asked.name);
            processor.setUpdateReferences(true);
            processor.setUpdateTextualMatches(false);
            processor.setUpdateQualifiedNames(false);
            processor.setRenameSubpackages(asked.below);
        }, problems, monitor);
        List<IJavaElement> near = new ArrayList<>();
        for (IJavaElement child : ((IPackageFragmentRoot) fragment.getParent()).getChildren()) {
            if (child.equals(fragment) || asked.below && child.getElementName().startsWith(fragment.getElementName() + ".")) {
                for (ICompilationUnit unit : ((IPackageFragment) child).getCompilationUnits()) {
                    Collections.addAll(near, unit.getTypes());
                }
            }
        }
        return checked("Move package " + fragment.getElementName() + " to " + asked.name, change,
                JavaUsages.around(near, IJavaSearchConstants.REFERENCES, monitor), null, problems, monitor);
    }

    // ---- What they share ---------------------------------------------------------------------------

    /** Checks a refactoring as JDT does, its choices set in between, and has it say what it would change. */
    private static Change made(Refactoring refactoring, Setup setup, List<Problem> problems, IProgressMonitor monitor) throws CoreException, Refused {
        refuse(refactoring.checkInitialConditions(monitor), "It cannot be done here");
        setup.run();
        RefactoringStatus status = refactoring.checkFinalConditions(monitor);
        for (RefactoringStatusEntry entry : status.getEntries()) {
            Problem problem = problem(entry);
            if (!problems.contains(problem)) {
                problems.add(problem);
            }
        }
        if (status.hasError()) {
            throw new Refused(status.getMessageMatchingSeverity(status.getSeverity()));
        }
        if (monitor.isCanceled()) {
            throw new OperationCanceledException();
        }
        return refactoring.createChange(monitor);
    }

    private static Made checked(String title, Change change, Set<ICompilationUnit> around, SignatureCalls calls, List<Problem> problems, IProgressMonitor monitor)
            throws CoreException, Refused, RefactoredFiles.Unknown {
        RefactoredFiles files = new RefactoredFiles();
        files.add(change, monitor);
        List<RefactoredFiles.Wrong> wrong = files.broken(around, calls == null ? (after, ast) -> {
        } : calls::look, monitor);
        if (!wrong.isEmpty()) {
            for (RefactoredFiles.Wrong each : wrong) {
                problems.add(new Problem("error", each.text(), each.path(), each.line()));
            }
            RefactoredFiles.Wrong first = wrong.get(0);
            throw new Refused("The code would not compile: " + first.text() + " (" + java.nio.file.Path.of(first.path()).getFileName() + ":" + first.line() + ")");
        }
        if (calls != null) {
            calls.judge(problems);
        }
        List<RefactoredFiles.File> answered = files.answer();
        if (answered.isEmpty()) {
            throw new Refused("It would change nothing");
        }
        return new Made(null, title, problems, null, answered);
    }

    private static Problem problem(RefactoringStatusEntry entry) {
        String severity = switch (entry.getSeverity()) {
            case RefactoringStatus.INFO, RefactoringStatus.OK -> "info";
            case RefactoringStatus.WARNING -> "warning";
            default -> "error";
        };
        if (entry.getContext() != null && entry.getContext().getCorrespondingElement() instanceof IJavaElement element
                && element.getAncestor(IJavaElement.COMPILATION_UNIT) instanceof ICompilationUnit unit) {
            try {
                int line = element instanceof IMember member && member.getNameRange() != null
                        ? JavaUsages.lineOf(unit.getSource(), member.getNameRange().getOffset()) : 0;
                return new Problem(severity, entry.getMessage(), RefactoredFiles.pathOf(unit).toString(), line);
            } catch (JavaModelException | RefactoredFiles.Unknown error) {
                // It is said without where.
            }
        }
        return new Problem(severity, entry.getMessage(), null, 0);
    }

    /** What went wrong in JDT itself, which may say nothing. */
    private static String sayOf(Exception error) {
        return error.getMessage() == null || error.getMessage().isBlank() ? error.getClass().getSimpleName() : error.getMessage();
    }

    static void refuse(RefactoringStatus status, String otherwise) throws Refused {
        if (status != null && status.hasError()) {
            String said = status.getMessageMatchingSeverity(status.getSeverity());
            throw new Refused(said == null || said.isBlank() ? otherwise : said);
        }
    }

    private static IMember[] chosen(IMember[] members, Collection<String> ids) throws Refused {
        IMember[] chosen = Arrays.stream(members).filter(member -> ids.contains(member.getHandleIdentifier())).toArray(IMember[]::new);
        if (chosen.length == 0 || chosen.length != Set.copyOf(ids).size()) {
            throw new Refused("The members are not what they were: ask again");
        }
        return chosen;
    }

    private static org.eclipse.jdt.internal.corext.codemanipulation.CodeGenerationSettings settings(IMember member) {
        return PreferenceManager.getCodeGenerationSettings(member.getCompilationUnit());
    }

    private static boolean isWholeFile(IType type) throws JavaModelException {
        return type.getDeclaringType() == null && type.getCompilationUnit().getTypes().length == 1;
    }

    private static Choice choice(IMember member, boolean chosen) throws JavaModelException {
        int flags = member.getFlags();
        boolean canBeAbstract = member instanceof IMethod method && !method.isConstructor() && !Flags.isStatic(flags) && !Flags.isAbstract(flags)
                && !Flags.isPrivate(flags);
        return new Choice(member.getHandleIdentifier(), textOf(member), kindOf(member), chosen, canBeAbstract);
    }

    static String kindOf(IJavaElement element) {
        try {
            return switch (element) {
                case IType type -> type.isInterface() ? "interface" : type.isEnum() ? "enum" : type.isRecord() ? "record" : "class";
                case IMethod method -> method.isConstructor() ? "constructor" : "method";
                case IField field -> field.isEnumConstant() ? "constant" : "field";
                case IPackageFragment fragment -> "package";
                default -> "element";
            };
        } catch (JavaModelException error) {
            return "element";
        }
    }

    /** An element as a person reads it: {@code area(int): double}, with its class before it where that helps. */
    static String textOf(IJavaElement element) {
        try {
            return switch (element) {
                case IMethod method -> {
                    List<String> types = new ArrayList<>();
                    for (String type : method.getParameterTypes()) {
                        types.add(Signature.getSignatureSimpleName(type));
                    }
                    yield method.getElementName() + "(" + String.join(", ", types) + ")"
                            + (method.isConstructor() ? "" : ": " + Signature.getSignatureSimpleName(method.getReturnType()));
                }
                case IField field when !field.isEnumConstant() -> field.getElementName() + ": " + Signature.getSignatureSimpleName(field.getTypeSignature());
                case IType type when type.isAnonymous() -> "an unnamed class in " + type.getCompilationUnit().getElementName();
                default -> element.getElementName();
            };
        } catch (JavaModelException error) {
            return element.getElementName();
        }
    }

    /** JDT's questions, which a person answers by the preview: yes to each. */
    private static final class Answers implements IReorgQueries, IConfirmQuery {
        @Override
        public IConfirmQuery createYesNoQuery(String title, boolean allowCancel, int id) {
            return this;
        }

        @Override
        public IConfirmQuery createYesYesToAllNoNoToAllQuery(String title, boolean allowCancel, int id) {
            return this;
        }

        @Override
        public IConfirmQuery createSkipQuery(String title, int id) {
            return this;
        }

        @Override
        public boolean confirm(String question) {
            return true;
        }

        @Override
        public boolean confirm(String question, Object[] elements) {
            return true;
        }
    }
}
