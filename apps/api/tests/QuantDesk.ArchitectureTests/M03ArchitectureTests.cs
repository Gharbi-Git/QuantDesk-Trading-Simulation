
using System.Reflection;
using System.Reflection.Emit;
using QuantDesk.Modules.StrategyRegistry.Domain.Entities;
using Xunit;

namespace QuantDesk.ArchitectureTests;

public sealed class M03ArchitectureTests
{
    private const string ModuleNamespace =
        "QuantDesk.Modules.StrategyRegistry";

    private const string DomainNamespace =
        ModuleNamespace + ".Domain";

    private const string ApplicationNamespace =
        ModuleNamespace + ".Application";

    private const string InfrastructureNamespace =
        ModuleNamespace + ".Infrastructure";

    private const BindingFlags DeclaredMembers =
        BindingFlags.Public |
        BindingFlags.NonPublic |
        BindingFlags.Instance |
        BindingFlags.Static |
        BindingFlags.DeclaredOnly;

    private static readonly IReadOnlyDictionary<ushort, OpCode>
        OpCodeMap = typeof(OpCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.FieldType == typeof(OpCode))
            .Select(field => (OpCode)field.GetValue(null)!)
            .GroupBy(opcode => unchecked((ushort)opcode.Value))
            .ToDictionary(
                group => group.Key,
                group => group.First());

    // ---------------------------------------------------
    // Architecture rules
    // ---------------------------------------------------

    [Fact]
    public void DomainDoesNotDependOnOuterLayers()
    {
        AssertNoForbiddenDependencies(
            DomainNamespace,
            dependency =>
                IsWithin(dependency, ApplicationNamespace) ||
                IsWithin(dependency, InfrastructureNamespace) ||
                IsWithin(dependency, "QuantDesk.Api") ||
                IsPersistenceOrHttpFramework(dependency));
    }

    [Fact]
    public void ApplicationDoesNotDependOnInfrastructureOrApi()
    {
        AssertNoForbiddenDependencies(
            ApplicationNamespace,
            dependency =>
                IsWithin(dependency, InfrastructureNamespace) ||
                IsWithin(dependency, "QuantDesk.Api") ||
                IsPersistenceOrHttpFramework(dependency));
    }

    [Fact]
    public void InfrastructureDoesNotDependOnApi()
    {
        AssertNoForbiddenDependencies(
            InfrastructureNamespace,
            dependency =>
                IsWithin(dependency, "QuantDesk.Api"));
    }

    [Fact]
    public void CrossModuleDependenciesUseApprovedBoundaries()
    {
        var violations = new SortedSet<string>(
            StringComparer.Ordinal);

        foreach (var source in GetModuleTypes())
        {
            foreach (var dependency in GetDependencies(source))
            {
                if (!IsWithin(dependency, "QuantDesk") ||
                    IsWithin(dependency, ModuleNamespace))
                {
                    continue;
                }

                // M03 uses the existing shared PostgreSQL
                // context and identity foreign-key mapping.
                //
                // These dependencies are permitted only
                // inside the persistence infrastructure.

                if (IsWithin(
                        source,
                        InfrastructureNamespace + ".Persistence") &&
                    IsApprovedPersistenceDependency(dependency))
                {
                    continue;
                }

                violations.Add(
                    $"{source.FullName} -> {dependency.FullName}");
            }
        }

        Assert.Empty(violations);
    }

    // ---------------------------------------------------
    // Dependency scanner regression
    // ---------------------------------------------------

    [Fact]
    public void ScannerDetectsSignatureAndMethodBodyDependencies()
    {
        var dependencies = GetDependencies(
            typeof(DependencyProbe));

        Assert.Contains(
            typeof(Uri),
            dependencies);

        Assert.Contains(
            typeof(System.Net.Http.HttpClient),
            dependencies);
    }

    private sealed class DependencyProbe
    {
        public Uri? Location { get; init; }

        public Type GetMethodBodyDependency()
        {
            return typeof(System.Net.Http.HttpClient);
        }
    }

    // ---------------------------------------------------
    // Namespace policies
    // ---------------------------------------------------

    private static bool IsPersistenceOrHttpFramework(
        Type dependency)
    {
        return
            IsWithin(dependency, "Microsoft.EntityFrameworkCore") ||
            IsWithin(dependency, "Npgsql") ||
            IsWithin(dependency, "Microsoft.AspNetCore") ||
            IsWithin(dependency, "System.Data");
    }

    private static bool IsApprovedPersistenceDependency(
        Type dependency)
    {
        return dependency.FullName is
            "QuantDesk.Modules.Infrastructure.Persistence.QuantDeskDbContext"
            or
            "QuantDesk.Modules.Administration.Domain.Entities.Utilisateur";
    }

    private static bool IsWithin(
        Type type,
        string namespacePrefix)
    {
        var typeNamespace = type.Namespace ?? string.Empty;

        return string.Equals(
                   typeNamespace,
                   namespacePrefix,
                   StringComparison.Ordinal) ||
               typeNamespace.StartsWith(
                   namespacePrefix + ".",
                   StringComparison.Ordinal);
    }

    private static Type[] GetModuleTypes()
    {
        var types = typeof(ResearchProject)
            .Assembly
            .GetTypes()
            .Where(type => IsWithin(type, ModuleNamespace))
            .ToArray();

        Assert.NotEmpty(types);

        return types;
    }

    private static void AssertNoForbiddenDependencies(
        string sourceNamespace,
        Func<Type, bool> isForbidden)
    {
        var sourceTypes = GetModuleTypes()
            .Where(type => IsWithin(type, sourceNamespace))
            .ToArray();

        // Prevent a passing test when a namespace
        // changes and no types are actually inspected.

        Assert.NotEmpty(sourceTypes);

        var violations = new SortedSet<string>(
            StringComparer.Ordinal);

        foreach (var source in sourceTypes)
        {
            foreach (var dependency in GetDependencies(source))
            {
                if (isForbidden(dependency))
                {
                    violations.Add(
                        $"{source.FullName} -> {dependency.FullName}");
                }
            }
        }

        Assert.Empty(violations);
    }

    // ---------------------------------------------------
    // Compiled dependency inspection
    // ---------------------------------------------------

    private static HashSet<Type> GetDependencies(Type source)
    {
        var dependencies = new HashSet<Type>();

        void AddType(Type? type)
        {
            if (type is null || type.IsGenericParameter)
            {
                return;
            }

            if (type.HasElementType)
            {
                AddType(type.GetElementType());
                return;
            }

            if (type.IsGenericType)
            {
                dependencies.Add(
                    type.GetGenericTypeDefinition());

                foreach (var argument in type.GetGenericArguments())
                {
                    AddType(argument);
                }

                return;
            }

            dependencies.Add(type);
        }

        void AddGenericConstraints(
            IEnumerable<Type> arguments)
        {
            foreach (var argument in arguments)
            {
                if (argument.IsGenericParameter)
                {
                    foreach (var constraint in
                             argument.GetGenericParameterConstraints())
                    {
                        AddType(constraint);
                    }
                }
                else
                {
                    AddType(argument);
                }
            }
        }

        void AddAttributes(MemberInfo member)
        {
            foreach (var attribute in member.GetCustomAttributesData())
            {
                AddType(attribute.AttributeType);
            }
        }

        void AddMember(MemberInfo member)
        {
            AddType(member.DeclaringType);

            switch (member)
            {
                case Type type:
                    AddType(type);
                    break;

                case FieldInfo field:
                    AddType(field.FieldType);
                    break;

                case MethodInfo method:
                    AddType(method.ReturnType);

                    foreach (var parameter in method.GetParameters())
                    {
                        AddType(parameter.ParameterType);
                    }

                    AddGenericConstraints(
                        method.GetGenericArguments());
                    break;

                case ConstructorInfo constructor:
                    foreach (var parameter in
                             constructor.GetParameters())
                    {
                        AddType(parameter.ParameterType);
                    }
                    break;
            }
        }

        AddType(source.BaseType);

        AddAttributes(source);

        AddGenericConstraints(
            source.GetGenericArguments());

        foreach (var implementedInterface in source.GetInterfaces())
        {
            AddType(implementedInterface);
        }

        foreach (var field in source.GetFields(DeclaredMembers))
        {
            AddMember(field);
            AddAttributes(field);
        }

        foreach (var property in source.GetProperties(DeclaredMembers))
        {
            AddType(property.PropertyType);
            AddAttributes(property);

            foreach (var parameter in property.GetIndexParameters())
            {
                AddType(parameter.ParameterType);
            }
        }

        foreach (var eventInfo in source.GetEvents(DeclaredMembers))
        {
            AddType(eventInfo.EventHandlerType);
            AddAttributes(eventInfo);
        }

        var methods = source.GetMethods(DeclaredMembers)
            .Cast<MethodBase>()
            .Concat(source.GetConstructors(DeclaredMembers))
            .ToList();

        if (source.TypeInitializer is { } initializer &&
            !methods.Contains(initializer))
        {
            methods.Add(initializer);
        }

        foreach (var method in methods)
        {
            AddMember(method);
            AddAttributes(method);

            var body = method.GetMethodBody();

            if (body is null)
            {
                continue;
            }

            foreach (var local in body.LocalVariables)
            {
                AddType(local.LocalType);
            }

            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags ==
                    ExceptionHandlingClauseOptions.Clause)
                {
                    AddType(clause.CatchType);
                }
            }

            foreach (var member in ReadReferencedMembers(method))
            {
                AddMember(member);
            }
        }

        return dependencies;
    }

    // ---------------------------------------------------
    // IL metadata-token inspection
    // ---------------------------------------------------

    private static IEnumerable<MemberInfo> ReadReferencedMembers(
        MethodBase method)
    {
        var bytes = method.GetMethodBody()?.GetILAsByteArray();

        if (bytes is null)
        {
            yield break;
        }

        var typeArguments =
            method.DeclaringType?.GetGenericArguments();

        var methodArguments = method is MethodInfo methodInfo
            ? methodInfo.GetGenericArguments()
            : null;

        var offset = 0;

        while (offset < bytes.Length)
        {
            ushort value = bytes[offset++];

            // Two-byte CLR instruction.

            if (value == 0xfe)
            {
                value = (ushort)(0xfe00 | bytes[offset++]);
            }

            if (!OpCodeMap.TryGetValue(value, out var opcode))
            {
                throw new InvalidDataException(
                    $"Unknown IL opcode in {method.Name}.");
            }

            switch (opcode.OperandType)
            {
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineType:
                case OperandType.InlineTok:
                {
                    var token = BitConverter.ToInt32(
                        bytes,
                        offset);

                    var member = method.Module.ResolveMember(
                        token,
                        typeArguments,
                        methodArguments);

                    if (member is null)
                    {
                        throw new InvalidDataException(
                            $"Unresolved IL token in {method.Name}.");
                    }

                    yield return member;

                    offset += sizeof(int);
                    break;
                }

                case OperandType.InlineNone:
                    break;

                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    offset += 1;
                    break;

                case OperandType.InlineVar:
                    offset += 2;
                    break;

                case OperandType.InlineBrTarget:
                case OperandType.InlineI:
                case OperandType.InlineString:
                case OperandType.ShortInlineR:
                    offset += 4;
                    break;

                case OperandType.InlineI8:
                case OperandType.InlineR:
                    offset += 8;
                    break;

                case OperandType.InlineSwitch:
                {
                    var count = BitConverter.ToInt32(
                        bytes,
                        offset);

                    offset += sizeof(int) +
                              count * sizeof(int);

                    break;
                }

                default:
                    throw new NotSupportedException(
                        $"Unsupported IL operand " +
                        $"{opcode.OperandType} in {method.Name}.");
            }
        }
    }
}
