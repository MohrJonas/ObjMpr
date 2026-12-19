namespace Mohr.Jonas.ObjMpr;

/// <summary>
/// Controls how members that are neither bound, ignored nor auto-mapped are handled when an <see cref="ObjectMapper{TSourceClass, TTargetClass}"/> is constructed.
/// </summary>
/// <remarks>
/// Options can be combined with <c>|</c>, for example <c>ThrowOnUnhandledSourceMember | ThrowOnUnhandledTargetMember</c>.
/// Members are matched by name. A member counts as handled if a member with the same name on the same side is bound, ignored or auto-mapped.
/// Validation stops at the first unhandled member it finds, so only that one is named in the exception message.
/// </remarks>
[Flags]
public enum UnhandledMemberOptions
{
    /// <summary>
    /// Unhandled members are skipped without an error. This is the default. It has no effect when combined with a <c>ThrowOn...</c> option.
    /// </summary>
    Ignore = 1,

    /// <summary>
    /// Throws an <see cref="InvalidOperationException"/> during construction if a readable source field or property is not bound, ignored or auto-mapped.
    /// </summary>
    ThrowOnUnhandledSourceMember = 2,

    /// <summary>
    /// Throws an <see cref="InvalidOperationException"/> during construction if a writable target field or property is not bound, ignored or auto-mapped.
    /// </summary>
    ThrowOnUnhandledTargetMember = 4
}
