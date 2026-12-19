using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Mohr.Jonas.ObjMpr;

internal static class ThrowHelper
{
    private const string TypeNameFallback = "<unknown>";

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowMemberNoFieldOrProperty(MemberInfo memberInfo)
        => throw new ArgumentException($"Member '{memberInfo.Name}' of type '{GetFullNameOrFallBack(memberInfo.DeclaringType)}' is not a field or property");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowNoMemberExpression(Expression expression)
        => throw new ArgumentException($"Member factory has to be a MemberExpression, not a '{GetFullNameOrFallBack(expression.GetType())}'");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowMemberNotDirectlyAccessed(Expression expression)
        => throw new ArgumentException($"Member factory has to access a member directly on its parameter, not '{expression}'");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowMemberNotWritable(MemberInfo memberInfo)
        => throw new ArgumentException($"Member '{memberInfo.Name}' of type '{GetFullNameOrFallBack(memberInfo.DeclaringType)}' is not writable");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowMemberNotAssignableFromList(MemberInfo memberInfo)
        => throw new ArgumentException($"Member '{memberInfo.Name}' of type '{GetFullNameOrFallBack(memberInfo.DeclaringType)}' cannot hold a List<T>. Its type must be a base type of List<T>, such as IEnumerable<T>, ICollection<T> or List<T>. Arrays are not supported");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowMemberAlreadyMapped(MemberInfo memberInfo)
        => throw new InvalidOperationException($"Target member '{memberInfo.Name}' of type '{GetFullNameOrFallBack(memberInfo.DeclaringType)}' is already bound or ignored");

    [DoesNotReturn]
    [StackTraceHidden]
    internal static void ThrowUnhandledMember(string role, MemberInfo memberInfo)
        => throw new InvalidOperationException($"Unhandled {role} member '{memberInfo.Name}' of type '{GetFullNameOrFallBack(memberInfo.DeclaringType)}'. Bind or ignore it, or adjust UnhandledMemberOptions");

    [StackTraceHidden]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static string GetFullNameOrFallBack(Type? type)
        => type?.FullName ?? type?.Name ?? TypeNameFallback;
}
