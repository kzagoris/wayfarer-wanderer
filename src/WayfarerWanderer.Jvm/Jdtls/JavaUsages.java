package wayfarer.jdtls;

import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashSet;
import java.util.List;
import java.util.Set;
import java.util.function.Predicate;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.core.runtime.OperationCanceledException;
import org.eclipse.core.runtime.ProgressMonitorWrapper;
import org.eclipse.jdt.core.Flags;
import org.eclipse.jdt.core.ICompilationUnit;
import org.eclipse.jdt.core.IField;
import org.eclipse.jdt.core.IJavaElement;
import org.eclipse.jdt.core.IMember;
import org.eclipse.jdt.core.IMethod;
import org.eclipse.jdt.core.ISourceRange;
import org.eclipse.jdt.core.IType;
import org.eclipse.jdt.core.ITypeHierarchy;
import org.eclipse.jdt.core.JavaModelException;
import org.eclipse.jdt.core.dom.ASTNode;
import org.eclipse.jdt.core.dom.ASTParser;
import org.eclipse.jdt.core.search.IJavaSearchConstants;
import org.eclipse.jdt.core.search.SearchEngine;
import org.eclipse.jdt.core.search.SearchMatch;
import org.eclipse.jdt.core.search.SearchParticipant;
import org.eclipse.jdt.core.search.SearchPattern;
import org.eclipse.jdt.core.search.SearchRequestor;
import org.eclipse.jdt.internal.corext.dom.IASTSharedValues;
import org.eclipse.jdt.internal.corext.refactoring.rename.MethodChecks;

/** Where an element is used, by JDT's search of the workspace. */
final class JavaUsages {
    /** The most usages an answer lists, and the most of them that are looked at: with more, no list would be read. */
    private static final int MOST = 2000;

    /** A usage: its file and line, the line's text or what it is, and which kind (use, comment, unsure, overrides, overridden, error). */
    record Usage(String path, int line, String text, String kind) {
    }

    private JavaUsages() {
    }

    /** What still uses a member, but the member itself: its references, and the methods it overrides or is overridden by. */
    static List<Usage> of(IMember member, List<Refactorings.Problem> problems, IProgressMonitor monitor) throws CoreException, RefactoredFiles.Unknown {
        List<Usage> usages = new ArrayList<>();
        ISourceRange own = member.getSourceRange();
        List<SearchMatch> matches = new ArrayList<>();
        boolean isWhole = search(List.of(member), IJavaSearchConstants.REFERENCES, match -> {
            if (matches.size() == MOST) {
                return false;
            }
            return matches.add(match);
        }, monitor);
        if (!isWhole) {
            problems.add(new Refactorings.Problem("warning", "It is used in more than " + MOST + " places: the first of them are listed", null, 0));
        }
        for (SearchMatch match : matches) {
            ICompilationUnit unit = unitOf(match);
            if (unit == null) {
                continue;
            }
            int offset = match.getOffset();
            if (unit.equals(member.getCompilationUnit().getPrimary()) && offset >= own.getOffset() && offset < own.getOffset() + own.getLength()) {
                continue;
            }
            String source = unit.getSource();
            usages.add(new Usage(RefactoredFiles.pathOf(unit).toString(), lineOf(source, offset), textAt(source, offset),
                    match.isInsideDocComment() ? "comment" : match.getAccuracy() == SearchMatch.A_ACCURATE ? "use" : "unsure"));
        }
        if (member instanceof IMethod method && !method.isConstructor() && MethodChecks.isVirtual(method)) {
            IType type = method.getDeclaringType();
            ITypeHierarchy hierarchy = type.newTypeHierarchy(monitor);
            for (IType above : hierarchy.getAllSupertypes(type)) {
                for (IMethod found : above.findMethods(method) instanceof IMethod[] same ? same : new IMethod[0]) {
                    if (!Flags.isPrivate(found.getFlags()) && !Flags.isStatic(found.getFlags())) {
                        usages.add(at(method, "overrides", "It overrides " + above.getElementName() + "." + Refactorings.textOf(found)));
                    }
                }
            }
            for (IType below : hierarchy.getAllSubtypes(type)) {
                for (IMethod found : below.findMethods(method) instanceof IMethod[] same ? same : new IMethod[0]) {
                    if (found.getCompilationUnit() != null) {
                        usages.add(at(found, "overridden", below.getElementName() + "." + Refactorings.textOf(found) + " overrides it"));
                    }
                }
            }
        }
        if (member instanceof IMethod method && method.isMainMethod()) {
            usages.add(at(method, "unsure", "A program starts at it"));
        }
        return usages;
    }

    private static Usage at(IMember member, String kind, String text) throws JavaModelException, RefactoredFiles.Unknown {
        ICompilationUnit unit = member.getCompilationUnit();
        return new Usage(RefactoredFiles.pathOf(unit).toString(), lineOf(unit.getSource(), member.getNameRange().getOffset()), text, kind);
    }

    /** Says what a field's value does as it is worked out, which is not done any more once the field is gone. */
    static void effects(IMember member, List<Refactorings.Problem> problems) throws JavaModelException, RefactoredFiles.Unknown {
        if (!(member instanceof IField field) || field.isEnumConstant()) {
            return;
        }
        ASTParser parser = ASTParser.newParser(IASTSharedValues.SHARED_AST_LEVEL);
        parser.setKind(ASTParser.K_CLASS_BODY_DECLARATIONS);
        parser.setSource(field.getSource().toCharArray());
        ASTNode parsed = parser.createAST(null);
        if (SignatureCalls.hasEffect(parsed)) {
            problems.add(new Refactorings.Problem("warning", "What " + field.getElementName() + " is set to is worked out by a call or change, which is not made any more",
                    RefactoredFiles.pathOf(field.getCompilationUnit()).toString(), lineOf(field.getCompilationUnit().getSource(), field.getNameRange().getOffset())));
        }
    }

    /** The files that use any of these, to be compiled again beside those changed; refused where they are too many for that, as the code could not be told to be right then. */
    static Set<ICompilationUnit> around(Collection<? extends IJavaElement> elements, int limitTo, IProgressMonitor monitor) throws CoreException, Refactorings.Refused {
        Set<ICompilationUnit> units = new LinkedHashSet<>();
        boolean isWhole = search(elements, limitTo, match -> {
            ICompilationUnit unit = unitOf(match);
            return unit == null || units.contains(unit) || units.size() < RefactoredFiles.MOST_AROUND && units.add(unit);
        }, monitor);
        if (!isWhole) {
            throw new Refactorings.Refused("More than " + RefactoredFiles.MOST_AROUND + " files use it, too many to compile with the change and see that they stay right");
        }
        return units;
    }

    /** Gives what is found one by one, and stops looking once that is not taken any more; whether all was. */
    private static boolean search(Collection<? extends IJavaElement> elements, int limitTo, Predicate<SearchMatch> takes, IProgressMonitor monitor) throws CoreException {
        SearchPattern pattern = null;
        for (IJavaElement element : elements) {
            SearchPattern one = SearchPattern.createPattern(element, limitTo, SearchPattern.R_EXACT_MATCH | SearchPattern.R_CASE_SENSITIVE | SearchPattern.R_ERASURE_MATCH);
            if (one != null) {
                pattern = pattern == null ? one : SearchPattern.createOrPattern(pattern, one);
            }
        }
        if (pattern == null) {
            return true;
        }
        boolean[] full = new boolean[1];
        IProgressMonitor until = new ProgressMonitorWrapper(monitor) {
            @Override
            public boolean isCanceled() {
                return full[0] || super.isCanceled();
            }
        };
        try {
            new SearchEngine().search(pattern, new SearchParticipant[] {SearchEngine.getDefaultSearchParticipant()}, SearchEngine.createWorkspaceScope(), new SearchRequestor() {
                @Override
                public void acceptSearchMatch(SearchMatch match) {
                    full[0] = full[0] || !takes.test(match);
                }
            }, until);
        } catch (OperationCanceledException given) {
            if (!full[0]) {
                throw given;
            }
        }
        return !full[0];
    }

    private static ICompilationUnit unitOf(SearchMatch match) {
        return match.getElement() instanceof IJavaElement element && element.getAncestor(IJavaElement.COMPILATION_UNIT) instanceof ICompilationUnit unit ? unit.getPrimary() : null;
    }

    static int lineOf(String source, int offset) {
        int line = 1;
        for (int i = 0; i < Math.min(offset, source.length()); i++) {
            char c = source.charAt(i);
            if (c == '\n' || c == '\r' && (i + 1 == source.length() || source.charAt(i + 1) != '\n')) {
                line++;
            }
        }
        return line;
    }

    static String textAt(String source, int offset) {
        int start = Math.max(source.lastIndexOf('\n', Math.max(0, offset - 1)), source.lastIndexOf('\r', Math.max(0, offset - 1))) + 1;
        int end = start;
        while (end < source.length() && source.charAt(end) != '\n' && source.charAt(end) != '\r') {
            end++;
        }
        String line = source.substring(Math.min(start, end), end).strip();
        return line.length() > 200 ? line.substring(0, 200) + "…" : line;
    }
}
