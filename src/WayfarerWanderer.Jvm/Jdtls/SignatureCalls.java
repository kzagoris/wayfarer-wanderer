package wayfarer.jdtls;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import org.eclipse.core.runtime.CoreException;
import org.eclipse.core.runtime.IProgressMonitor;
import org.eclipse.jdt.core.IJavaElement;
import org.eclipse.jdt.core.ICompilationUnit;
import org.eclipse.jdt.core.IMethod;
import org.eclipse.jdt.core.IType;
import org.eclipse.jdt.core.Signature;
import org.eclipse.jdt.core.dom.ASTNode;
import org.eclipse.jdt.core.dom.ASTVisitor;
import org.eclipse.jdt.core.dom.Assignment;
import org.eclipse.jdt.core.dom.ClassInstanceCreation;
import org.eclipse.jdt.core.dom.CompilationUnit;
import org.eclipse.jdt.core.dom.ConstructorInvocation;
import org.eclipse.jdt.core.dom.EnumConstantDeclaration;
import org.eclipse.jdt.core.dom.Expression;
import org.eclipse.jdt.core.dom.IMethodBinding;
import org.eclipse.jdt.core.dom.MethodInvocation;
import org.eclipse.jdt.core.dom.PostfixExpression;
import org.eclipse.jdt.core.dom.PrefixExpression;
import org.eclipse.jdt.core.dom.SuperConstructorInvocation;
import org.eclipse.jdt.core.dom.SuperMethodInvocation;
import org.eclipse.jdt.internal.corext.refactoring.rename.RippleMethodFinder2;

/**
 * The calls of the files a change of signature reaches, as they were and as they would be: one that would run another method
 * than it did (an overload the new signature takes calls from, or loses them to) compiles, and so is looked for here; and an
 * argument that does something as it is worked out is said where the change drops it or works it out in another order.
 */
final class SignatureCalls {
    /** A call: whether it is of the method whose signature changes, and where it is. */
    private record Call(boolean isOfIt, String path, int line, String text) {
    }

    private final Set<IMethod> family;
    private final Map<String, Set<String>> others = new LinkedHashMap<>();
    private final String name;
    private final int count;
    private final List<Integer> removed = new ArrayList<>();
    private final boolean isReordered;
    private final Map<String, List<Call>> before = new LinkedHashMap<>();
    private final Map<String, List<Call>> after = new LinkedHashMap<>();
    private final List<Refactorings.Problem> said = new ArrayList<>();

    private SignatureCalls(Set<IMethod> family, Refactorings.Asked asked, int had, String name) {
        this.family = family;
        this.name = name;
        count = asked.parameters().size();
        List<Integer> kept = asked.parameters().stream().map(Refactorings.Parameter::from).filter(from -> from >= 0).toList();
        for (int i = 0; i < had; i++) {
            if (!kept.contains(i)) {
                removed.add(i);
            }
        }
        isReordered = !kept.equals(kept.stream().sorted().toList());
    }

    static SignatureCalls of(IMethod method, Refactorings.Asked asked, IProgressMonitor monitor) throws CoreException {
        Set<IMethod> family = new HashSet<>();
        family.add(method);
        if (!method.isConstructor()) {
            family.addAll(List.of(RippleMethodFinder2.getRelatedMethods(method, monitor, null)));
        }
        SignatureCalls calls = new SignatureCalls(family, asked, method.getNumberOfParameters(), method.isConstructor() ? method.getElementName() : asked.name());
        // The methods that will have the new name and as many parameters but are others.
        for (IMethod one : family) {
            IType type = one.getDeclaringType();
            Set<String> known = calls.others.computeIfAbsent(type.getFullyQualifiedName(), key -> new HashSet<>());
            for (IMethod beside : type.getMethods()) {
                if (!family.contains(beside) && beside.getNumberOfParameters() == calls.count && (method.isConstructor() ? beside.isConstructor() : beside.getElementName().equals(calls.name))) {
                    known.add(parametersOf(beside));
                }
            }
        }
        return calls;
    }

    private static String parametersOf(IMethod method) {
        List<String> types = new ArrayList<>();
        for (String type : method.getParameterTypes()) {
            types.add(plain(Signature.getSignatureSimpleName(type)));
        }
        return String.join(",", types);
    }

    private static String plain(String type) {
        String erased = type.replaceAll("<.*>", "").replace("...", "[]");
        return erased.substring(erased.lastIndexOf('.') + 1);
    }

    private boolean isOfIt(IMethodBinding binding, boolean isAfter) {
        IMethodBinding declared = binding.getMethodDeclaration();
        if (!isAfter) {
            return declared.getJavaElement() instanceof IMethod method && family.contains(method);
        }
        Set<String> beside = others.get(declared.getDeclaringClass().getErasure().getBinaryName());
        if (beside == null || declared.getParameterTypes().length != count || !(declared.isConstructor() || declared.getName().equals(name))) {
            return false;
        }
        List<String> types = new ArrayList<>();
        for (var type : declared.getParameterTypes()) {
            types.add(plain(type.getName()));
        }
        return !beside.contains(String.join(",", types));
    }

    void look(boolean isAfter, CompilationUnit ast) {
        if (!(ast.getJavaElement() instanceof ICompilationUnit unit)) {
            return;
        }
        String path;
        try {
            path = RefactoredFiles.pathOf(unit).toString();
        } catch (RefactoredFiles.Unknown error) {
            return;
        }
        List<Call> calls = (isAfter ? after : before).computeIfAbsent(path, key -> new ArrayList<>());
        ast.accept(new ASTVisitor() {
            private void call(ASTNode node, IMethodBinding binding, List<?> arguments) {
                boolean isOfIt = binding != null && isOfIt(binding, isAfter);
                int line = ast.getLineNumber(node.getStartPosition());
                calls.add(new Call(isOfIt, path, line, binding == null ? "" : binding.getName()));
                if (!isAfter && isOfIt) {
                    arguments(arguments, path, line);
                }
            }

            @Override
            public void endVisit(MethodInvocation node) {
                call(node, node.resolveMethodBinding(), node.arguments());
            }

            @Override
            public void endVisit(SuperMethodInvocation node) {
                call(node, node.resolveMethodBinding(), node.arguments());
            }

            @Override
            public void endVisit(ClassInstanceCreation node) {
                call(node, node.resolveConstructorBinding(), node.arguments());
            }

            @Override
            public void endVisit(ConstructorInvocation node) {
                call(node, node.resolveConstructorBinding(), node.arguments());
            }

            @Override
            public void endVisit(SuperConstructorInvocation node) {
                call(node, node.resolveConstructorBinding(), node.arguments());
            }

            @Override
            public void endVisit(EnumConstantDeclaration node) {
                call(node, node.resolveConstructorBinding(), node.arguments());
            }
        });
    }

    private void arguments(List<?> arguments, String path, int line) {
        int acting = 0;
        for (int i = 0; i < arguments.size(); i++) {
            Expression argument = (Expression) arguments.get(i);
            if (!hasEffect(argument)) {
                continue;
            }
            acting++;
            if (removed.contains(i)) {
                said.add(new Refactorings.Problem("warning", "The call passes " + argument + " for a parameter that goes, so that is not run any more", path, line));
            }
        }
        if (isReordered && acting > 1) {
            said.add(new Refactorings.Problem("warning", "The arguments of the call do something as they are worked out, and will do it in another order", path, line));
        }
    }

    /** Whether working out an expression may do more than give its value. */
    static boolean hasEffect(ASTNode expression) {
        boolean[] found = new boolean[1];
        expression.accept(new ASTVisitor() {
            @Override
            public boolean visit(MethodInvocation node) {
                return !(found[0] = true);
            }

            @Override
            public boolean visit(SuperMethodInvocation node) {
                return !(found[0] = true);
            }

            @Override
            public boolean visit(ClassInstanceCreation node) {
                return !(found[0] = true);
            }

            @Override
            public boolean visit(Assignment node) {
                return !(found[0] = true);
            }

            @Override
            public boolean visit(PostfixExpression node) {
                return !(found[0] = true);
            }

            @Override
            public boolean visit(PrefixExpression node) {
                PrefixExpression.Operator operator = node.getOperator();
                if (operator == PrefixExpression.Operator.INCREMENT || operator == PrefixExpression.Operator.DECREMENT) {
                    found[0] = true;
                }
                return !found[0];
            }

            @Override
            public boolean visit(org.eclipse.jdt.core.dom.LambdaExpression node) {
                return false;
            }
        });
        return found[0];
    }

    /** Adds what the calls came to, and refuses where one would run another method. */
    void judge(List<Refactorings.Problem> problems) throws Refactorings.Refused {
        problems.addAll(said);
        Set<String> uncompared = new HashSet<>();
        for (Map.Entry<String, List<Call>> file : before.entrySet()) {
            List<Call> was = file.getValue();
            List<Call> is = after.getOrDefault(file.getKey(), List.of());
            if (was.size() != is.size()) {
                // A new argument that is a call itself: then only how many are of the method can be told.
                if (was.stream().filter(Call::isOfIt).count() != is.stream().filter(Call::isOfIt).count()) {
                    uncompared.add(file.getKey());
                }
                continue;
            }
            for (int i = 0; i < was.size(); i++) {
                if (was.get(i).isOfIt() != is.get(i).isOfIt()) {
                    Call call = was.get(i);
                    String why = call.isOfIt() ? "The call would run another method called " + is.get(i).text() + ", which fits its arguments better"
                            : "The call of another method called " + call.text() + " would run this one, whose new signature fits its arguments better";
                    problems.add(new Refactorings.Problem("error", why, call.path(), call.line()));
                    throw new Refactorings.Refused(why + " (" + java.nio.file.Path.of(call.path()).getFileName() + ":" + call.line() + ")");
                }
            }
        }
        for (String path : uncompared) {
            throw new Refactorings.Refused("Not as many calls as before would run the method in " + java.nio.file.Path.of(path).getFileName() + ": another method called " + name + " fits some better");
        }
    }
}
