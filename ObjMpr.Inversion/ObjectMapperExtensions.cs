namespace Mohr.Jonas.ObjMpr.Inversion;

/// <summary>
/// Provides extension methods for <see cref="ObjectMapper{TSourceClass, TTargetClass}"/>.
/// </summary>
public static class ObjectMapperExtensions
{
    /// <summary>
    /// Creates a mapper that maps in the opposite direction of <paramref name="mapper"/>.
    /// </summary>
    /// <typeparam name="TSourceClass">The source type of <paramref name="mapper"/>. It is the target type of the inverse mapper.</typeparam>
    /// <typeparam name="TTargetClass">The target type of <paramref name="mapper"/>. It is the source type of the inverse mapper.</typeparam>
    /// <param name="mapper">The mapper to invert. It is not modified.</param>
    /// <returns>A new mapper that copies every bound target member back to its source member.</returns>
    /// <remarks>
    /// Only mappers made of direct <c>Bind(source, target)</c> calls and automatic mapping can be inverted. Mappers that use a fallback, a mapping function, a nested mapper, <c>BindConverging</c> or <c>BindDiverging</c> cannot be inverted, because their values cannot be copied back unchanged.
    /// The inverse mapper uses default options: <c>AutoMapping</c> is off and <c>UnhandledMemberOptions</c> is <see cref="UnhandledMemberOptions.Ignore"/>. Automatic bindings of <paramref name="mapper"/> are reversed as explicit bindings, so the inverse mapper does not create any new ones.
    /// Members that are not bound in <paramref name="mapper"/> are not copied by the inverse mapper.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="mapper"/> contains a binding that cannot be inverted, or a member of <typeparamref name="TSourceClass"/> is bound to more than one member of <typeparamref name="TTargetClass"/>. The inverse mapper cannot bind the same member twice.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A bound member cannot be used in the inverse direction: a member of <typeparamref name="TSourceClass"/> is read-only, a member of <typeparamref name="TTargetClass"/> is write-only, or <typeparamref name="TSourceClass"/> has no parameterless constructor.
    /// </exception>
    public static ObjectMapper<TTargetClass, TSourceClass> Invert<TSourceClass, TTargetClass>(this ObjectMapper<TSourceClass, TTargetClass> mapper)
        where TSourceClass : class?
        where TTargetClass : class?
    {
        ArgumentNullException.ThrowIfNull(mapper);

        if (!mapper.OnlyDirectBindings)
            throw new InvalidOperationException("Only mappers made of direct Bind(source, target) calls and automatic mapping can be inverted. Mappers with a fallback, a mapping function, a nested mapper, BindConverging or BindDiverging cannot be inverted");

        return new ObjectMapper<TTargetClass, TSourceClass>(inverse =>
        {
            foreach (var (source, target) in mapper.DirectBindings)
                inverse.AddDirectBind(target, source);
        });
    }
}
