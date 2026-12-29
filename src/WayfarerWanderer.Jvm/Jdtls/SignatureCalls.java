package wayfarer.jdtls;

import java.util.ArrayList;
import java.util.Collections;
import java.util.HashSet;
import java.util.IdentityHashMap;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;
import java.util.TreeMap;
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
import org.eclipse.jdt.core.dom.CreationReference;
import org.eclipse.jdt.core.dom.EnumConstantDeclaration;
import org.eclipse.jdt.core.dom.Expression;
import org.eclipse.jdt.core.dom.ExpressionMethodReference;
import org.eclipse.jdt.core.dom.IMethodBinding;
import org.eclipse.jdt.core.dom.ITypeBinding;
import org.eclipse.jdt.core.dom.IVariableBinding;
import org.eclipse.jdt.core.dom.LambdaExpression;
import org.eclipse.jdt.core.dom.MethodInvocation;
import org.eclipse.jdt.core.dom.Modifier;
import org.eclipse.jdt.core.dom.NullLiteral;
import org.eclipse.jdt.core.dom.PostfixExpression;
import org.eclipse.jdt.core.dom.PrefixExpression;
import org.eclipse.jdt.core.dom.SimpleName;
import org.eclipse.jdt.core.dom.SuperConstructorInvocation;
import org.eclipse.jdt.core.dom.SuperMethodInvocation;
import org.eclipse.jdt.core.dom.SuperMethodReference;
import org.eclipse.jdt.core.dom.ThisExpression;
import org.eclipse.jdt.core.dom.TypeLiteral;
import org.eclipse.jdt.core.dom.TypeMethodReference;
import org.eclipse.jdt.internal.corext.refactoring.rename.RippleMethodFinder2;

/**
 * The calls of the files a change of signature reaches, as they were and as they would be: one that would run another method
 * than it did (an overload the new signature takes calls from, or loses them to) compiles, and so is looked for here; one of
 * another method that takes the value and would run an overload of its own for the new type is said; and so is an argument
 * that does something as it is worked out, where the change drops it or works it out on another side of one it may change.
 */
final class SignatureCalls {
    /** A call: whether it is of the method whose signature changes, where it is, and which method it runs (empty where that is not known), whole and as it is shown. */
    private record Call(boolean isOfIt, String path, int line, String text, String method, String shown) {
    }

    private final Set<IMethod> family;
    private final Map<String, Set<String>> others = new LinkedHashMap<>();
    private final String name;
    private final int had;
    private final int count;
    /** Which of the old parameters each of the new ones was, -1 for one added. */
    private final List<Integer> from;
    private final List<Integer> removed = new ArrayList<>();
    private final Map<String, List<Call>> before = new LinkedHashMap<>();
    private final Map<String, List<Call>> after = new LinkedHashMap<>();
    /** The calls of a superclass's constructor, apart: the change writes some that went without saying. */
    private final Map<String, List<Call>> supersBefore = new LinkedHashMap<>();
    private final Map<String, List<Call>> supersAfter = new LinkedHashMap<>();
    private final List<Refactorings.Problem> said = new ArrayList<>();

    private SignatureCalls(Set<IMethod> family, Refactorings.Asked asked, int had, String name) {
        this.family = family;
        this.name = name;
        this.had = had;
        count = asked.parameters().size();
        from = asked.parameters().stream().map(Refactorings.Parameter::from).toList();
        for (int i = 0; i < had; i++) {
            if (!from.contains(i)) {
                removed.add(i);
            }
        }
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
        ast.accept(new Looker(isAfter, ast, path));
    }

    /** Notes the calls of a file in an order that the change does not alter: the arguments of the method are looked through in the order they had, and those that go or come are not. */
    private final class Looker extends ASTVisitor {
        private final boolean isAfter;
        private final CompilationUnit ast;
        private final String path;
        private final List<Call> calls;
        private final List<Call> supers;
        private final Set<ASTNode> passed = Collections.newSetFromMap(new IdentityHashMap<>());

        Looker(boolean isAfter, CompilationUnit ast, String path) {
            this.isAfter = isAfter;
            this.ast = ast;
            this.path = path;
            calls = (isAfter ? after : before).computeIfAbsent(path, key -> new ArrayList<>());
            supers = (isAfter ? supersAfter : supersBefore).computeIfAbsent(path, key -> new ArrayList<>());
        }

        private boolean call(List<Call> to, ASTNode node, IMethodBinding binding, List<?> arguments) {
            boolean isOfIt = binding != null && isOfIt(binding, isAfter);
            int line = ast.getLineNumber(node.getStartPosition());
            to.add(new Call(isOfIt, path, line, binding == null ? "" : binding.getName(), binding == null ? "" : methodOf(binding, true), binding == null ? "" : methodOf(binding, false)));
            if (!isOfIt || arguments.isEmpty()) {
                return true;
            }
            Map<Integer, List<Expression>> kept = new TreeMap<>();
            for (int i = 0; i < arguments.size(); i++) {
                Expression argument = (Expression) arguments.get(i);
                int was = isAfter ? from.get(Math.min(i, count - 1)) : Math.min(i, had - 1);
                if (was >= 0 && !removed.contains(was)) {
                    kept.computeIfAbsent(was, key -> new ArrayList<>()).add(argument);
                }
                passed.add(argument);
            }
            if (!isAfter) {
                arguments(arguments, path, line);
            }
            for (List<Expression> of : kept.values()) {
                for (Expression argument : of) {
                    passed.remove(argument);
                    argument.accept(this);
                    passed.add(argument);
                }
            }
            return true;
        }

        @Override
        public boolean preVisit2(ASTNode node) {
            return !passed.contains(node);
        }

        @Override
        public boolean visit(MethodInvocation node) {
            return call(calls, node, node.resolveMethodBinding(), node.arguments());
        }

        @Override
        public boolean visit(SuperMethodInvocation node) {
            return call(calls, node, node.resolveMethodBinding(), node.arguments());
        }

        @Override
        public boolean visit(ClassInstanceCreation node) {
            return call(calls, node, node.resolveConstructorBinding(), node.arguments());
        }

        @Override
        public boolean visit(ConstructorInvocation node) {
            return call(calls, node, node.resolveConstructorBinding(), node.arguments());
        }

        @Override
        public boolean visit(SuperConstructorInvocation node) {
            return call(supers, node, node.resolveConstructorBinding(), node.arguments());
        }

        @Override
        public boolean visit(EnumConstantDeclaration node) {
            return call(calls, node, node.resolveConstructorBinding(), node.arguments());
        }

        @Override
        public boolean visit(ExpressionMethodReference node) {
            return call(calls, node, node.resolveMethodBinding(), List.of());
        }

        @Override
        public boolean visit(SuperMethodReference node) {
            return call(calls, node, node.resolveMethodBinding(), List.of());
        }

        @Override
        public boolean visit(TypeMethodReference node) {
            return call(calls, node, node.resolveMethodBinding(), List.of());
        }

        @Override
        public boolean visit(CreationReference node) {
            return call(calls, node, node.resolveMethodBinding(), List.of());
        }
    }

    /** A method by its name and parameters' types, as a person reads it or whole to compare: then with the class of one that is run by it alone, as which class's an object runs is the object's to say. */
    private static String methodOf(IMethodBinding binding, boolean isWhole) {
        IMethodBinding declared = binding.getMethodDeclaration();
        List<String> types = new ArrayList<>();
        for (ITypeBinding type : declared.getParameterTypes()) {
            types.add(isWhole ? type.getErasure().getQualifiedName() : type.getName());
        }
        return (isWhole && (declared.isConstructor() || Modifier.isStatic(declared.getModifiers())) ? declared.getDeclaringClass().getErasure().getQualifiedName() + "." : "") + declared.getName() + "(" + String.join(", ", types) + ")";
    }

    private void arguments(List<?> arguments, String path, int line) {
        for (int i = 0; i < arguments.size(); i++) {
            if (removed.contains(Math.min(i, had - 1)) && hasEffect((Expression) arguments.get(i))) {
                said.add(new Refactorings.Problem("warning", "The call passes " + arguments.get(i) + " for a parameter that goes, so that is not run any more", path, line));
            }
        }
        for (int i = 0; i < arguments.size(); i++) {
            for (int j = i + 1; j < arguments.size(); j++) {
                int first = from.indexOf(Math.min(i, had - 1)), second = from.indexOf(Math.min(j, had - 1));
                if (first < 0 || second < 0 || first <= second) {
                    continue;
                }
                Expression one = (Expression) arguments.get(i), other = (Expression) arguments.get(j);
                if (mayChange(one, other) || mayChange(other, one)) {
                    said.add(new Refactorings.Problem("warning", "The call works out " + one + " before " + other + ", and will do it after: one of them may change what the other gives", path, line));
                    return;
                }
            }
        }
    }

    /** Whether working out one expression may change what another gives, or what it does. */
    private static boolean mayChange(Expression acting, Expression other) {
        if (!hasEffect(acting) || other.resolveConstantExpressionValue() != null || other instanceof NullLiteral || other instanceof TypeLiteral || other instanceof ThisExpression
                || other instanceof LambdaExpression) {
            return false;
        }
        // A call has no way to a local variable: only what is written here changes it.
        return !(other instanceof SimpleName name && name.resolveBinding() instanceof IVariableBinding variable && !variable.isField()) || assigns(acting);
    }

    private static boolean assigns(Expression expression) {
        boolean[] found = new boolean[1];
        expression.accept(new ASTVisitor() {
            @Override
            public void preVisit(ASTNode node) {
                found[0] = found[0] || node instanceof Assignment || node instanceof PostfixExpression || node instanceof PrefixExpression;
            }
        });
        return found[0];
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
            public boolean visit(LambdaExpression node) {
                return false;
            }
        });
        return found[0];
    }

    /** Adds what the calls came to, and refuses where one would run another method. */
    void judge(List<Refactorings.Problem> problems) throws Refactorings.Refused {
        problems.addAll(said);
        for (Map.Entry<String, List<Call>> file : before.entrySet()) {
            compare(file.getValue(), after.getOrDefault(file.getKey(), List.of()), false, file.getKey(), problems);
        }
        for (Map.Entry<String, List<Call>> file : supersBefore.entrySet()) {
            compare(file.getValue(), supersAfter.getOrDefault(file.getKey(), List.of()), true, file.getKey(), problems);
        }
    }

    private void compare(List<Call> was, List<Call> is, boolean mayGrow, String path, List<Refactorings.Problem> problems) throws Refactorings.Refused {
        if (was.size() != is.size()) {
            long had = was.stream().filter(Call::isOfIt).count();
            long has = is.stream().filter(Call::isOfIt).count();
            if (mayGrow && is.size() > was.size() && has >= had) {
                return;
            }
            throw new Refactorings.Refused("The calls in " + java.nio.file.Path.of(path).getFileName() + " are not the same ones after it, so whether each still runs the method it did cannot be told");
        }
        for (int i = 0; i < was.size(); i++) {
            Call call = was.get(i);
            Call now = is.get(i);
            if (call.isOfIt() != now.isOfIt()) {
                String why = call.isOfIt() ? "The call would run another method called " + now.text() + ", which fits its arguments better"
                        : "The call of another method called " + call.text() + " would run this one, whose new signature fits its arguments better";
                problems.add(new Refactorings.Problem("error", why, call.path(), call.line()));
                throw new Refactorings.Refused(why + " (" + java.nio.file.Path.of(call.path()).getFileName() + ":" + call.line() + ")");
            }
            if (!call.isOfIt() && !call.method().isEmpty() && !now.method().isEmpty() && !call.method().equals(now.method())) {
                problems.add(new Refactorings.Problem("warning", "This runs " + call.shown() + ", and will run " + now.shown() + ": it fits the new type", call.path(), call.line()));
            }
        }
    }
}
