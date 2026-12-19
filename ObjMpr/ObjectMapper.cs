using System.Linq.Expressions;
using System.Reflection;

namespace Mohr.Jonas.ObjMpr;

/// <summary>
/// Maps instances of <typeparamref name="TSourceClass"/> onto new instances of <typeparamref name="TTargetClass"/>.
/// </summary>
/// <typeparam name="TSourceClass">The class to read values from.</typeparam>
/// <typeparam name="TTargetClass">The class to create. It must have a parameterless constructor.</typeparam>
/// <remarks>
/// All bindings are configured once in the constructor. Mapping only runs the prepared bindings, so one instance can be reused for any number of objects.
/// The type arguments may be nullable reference types, for example <c>Address?</c>. Mapping a <c>null</c> source throws <see cref="ArgumentNullException"/>.
/// </remarks>
/// <example>
/// <code>
/// var mapper = new ObjectMapper&lt;Customer, CustomerViewModel&gt;(c =>
/// {
///     c.AutoMapping = true;
///     c.Bind(s => s.FirstName, t => t.DisplayName);
/// });
///
/// CustomerViewModel viewModel = mapper.Map(customer);
/// </code>
/// </example>
public class ObjectMapper<TSourceClass, TTargetClass> where TSourceClass : class? where TTargetClass : class?
{
    /// <summary>
    /// Gets or sets whether fields and properties with the same name and exact type are bound automatically.
    /// </summary>
    /// <remarks>
    /// The value is read once, when the mapper is constructed. Changing it afterwards has no effect.
    /// Automatic bindings are added after the explicit ones. Members that are already bound or ignored are skipped. A source member that is already used by another binding is also skipped.
    /// Only public instance fields and properties are considered. A source member must be readable and a target member must be writable.
    /// </remarks>
    public bool AutoMapping { get; set; } = false;

    /// <summary>
    /// Gets or sets how source and target members that are neither bound nor ignored are handled.
    /// </summary>
    /// <remarks>
    /// The default is <c>UnhandledMemberOptions.Ignore</c>, which skips unhandled members without error.
    /// Combine the flags with <c>|</c> to check both sides. The check runs once, in the constructor, after automatic mapping.
    /// Only readable source members and writable target members are checked. If an unhandled member is found, the resulting <see cref="InvalidOperationException"/> names only the first one.
    /// </remarks>
    public UnhandledMemberOptions UnhandledMemberOptions { get; set; } = UnhandledMemberOptions.Ignore;

    private readonly List<Action<TSourceClass, TTargetClass>> _binds = [];
    private readonly List<(MemberInfo Source, MemberInfo Target)> _directBinds = [];
    private readonly HashSet<string> _mappedSourceMembers = [];
    private readonly HashSet<string> _mappedTargetMembers = [];
    private readonly Func<TTargetClass> _createTarget;

    /// <summary>
    /// Creates a mapper and configures it using the given callback.
    /// </summary>
    /// <param name="configure">
    /// Callback that registers the bindings, ignored members and options. It is called synchronously, once, before the constructor returns.
    /// </param>
    /// <remarks>
    /// The order of steps is: run <paramref name="configure"/>, apply automatic mapping if <see cref="AutoMapping"/> is set, validate <see cref="UnhandledMemberOptions"/>, and finally prepare the factory for <typeparamref name="TTargetClass"/>.
    /// Exceptions thrown by the <c>Bind</c>, <c>BindConverging</c>, <c>BindDiverging</c> and <c>Ignore</c> calls inside <paramref name="configure"/> propagate out of the constructor. The mapper cannot be changed after construction.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="configure"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// <typeparamref name="TTargetClass"/> has no parameterless constructor.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// A target member was bound or ignored more than once, or validation found an unhandled member.
    /// </exception>
    public ObjectMapper(Action<ObjectMapper<TSourceClass, TTargetClass>> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        configure(this);
        if (AutoMapping)
            ApplyAutoMapping();
        ValidateUnhandledMemberOptions();
        _createTarget = CreateTargetFactory();
    }

    private static Func<TTargetClass> CreateTargetFactory()
        => Expression.Lambda<Func<TTargetClass>>(Expression.New(typeof(TTargetClass))).Compile();

    private void ValidateUnhandledMemberOptions()
    {
        if (UnhandledMemberOptions.HasFlag(UnhandledMemberOptions.ThrowOnUnhandledSourceMember))
        {
            foreach (var memberInfo in GetCommonMemberInfos(typeof(TSourceClass)))
            {
                if (memberInfo.CanRead && !_mappedSourceMembers.Contains(memberInfo.Name))
                    ThrowHelper.ThrowUnhandledMember("source", memberInfo.Member);
            }
        }
        if (UnhandledMemberOptions.HasFlag(UnhandledMemberOptions.ThrowOnUnhandledTargetMember))
        {
            foreach (var memberInfo in GetCommonMemberInfos(typeof(TTargetClass)))
            {
                if (memberInfo.CanWrite && !_mappedTargetMembers.Contains(memberInfo.Name))
                    ThrowHelper.ThrowUnhandledMember("target", memberInfo.Member);
            }
        }
    }

    private void ApplyAutoMapping()
    {
        var sourceMembers = GetCommonMemberInfos(typeof(TSourceClass)).ToList();
        foreach (var targetMember in GetCommonMemberInfos(typeof(TTargetClass)))
        {
            if (!targetMember.CanWrite || _mappedTargetMembers.Contains(targetMember.Name))
                continue;

            var sourceMember = sourceMembers.FirstOrDefault(sm =>
                sm.CanRead
                && sm.Name == targetMember.Name
                && sm.ValueType == targetMember.ValueType
                && !_mappedSourceMembers.Contains(sm.Name));
            if (sourceMember is null)
                continue;

            AddDirectBind(sourceMember.Member, targetMember.Member);
        }
    }

    internal IReadOnlyList<(MemberInfo Source, MemberInfo Target)> DirectBindings => _directBinds;

    // Each bind adds exactly one entry to _binds, so equal counts mean that every bind is a direct member-to-member copy.
    internal bool OnlyDirectBindings => _directBinds.Count == _binds.Count;

    internal void AddDirectBind(MemberInfo sourceMember, MemberInfo targetMember)
    {
        if (!CommonMemberInfo.IsWritable(targetMember))
            ThrowHelper.ThrowMemberNotWritable(targetMember);

        var source = Expression.Parameter(typeof(TSourceClass), "source");
        var target = Expression.Parameter(typeof(TTargetClass), "target");
        var assign = Expression.Assign(
            Expression.MakeMemberAccess(target, targetMember),
            Expression.MakeMemberAccess(source, sourceMember)
        );

        _binds.Add(Expression.Lambda<Action<TSourceClass, TTargetClass>>(assign, source, target).Compile());
        _directBinds.Add((sourceMember, targetMember));
        RegisterSourceMember(sourceMember);
        RegisterTargetMember(targetMember);
    }

    private static IEnumerable<CommonMemberInfo> GetCommonMemberInfos(Type type)
    {
        return [
            ..(type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(pi => pi.GetIndexParameters().Length == 0).Select(pi => new CommonMemberInfo(pi))),
            ..(type.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(fi => new CommonMemberInfo(fi)))
        ];
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property. Both members must have the same type.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of both members.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Name</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Name</c>.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// Use the overloads with a <c>mapper</c> to convert between different types.
    /// Each selector must be a field or property accessed directly on its parameter. Nested or computed expressions such as <c>s => s.Name.Length</c> are rejected.
    /// The target member must be writable, so a read-only property or a <c>readonly</c> field is rejected.
    /// Each target member can be bound or ignored only once.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="sourceMemberFactory"/> or <paramref name="targetMemberFactory"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TSourceMember>> targetMemberFactory
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);

        AddBind(sourceMemberFactory, targetMemberFactory, static value => value);
        _directBinds.Add((GetMember(sourceMemberFactory), GetMember(targetMemberFactory)));
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property, converting it with the given mapper.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Id</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Name</c>.</param>
    /// <param name="mapper">Converts the source value to the type of the target member. It is called for every mapped object, even when the source value is default, so it must handle <c>null</c>.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// Selector rules and target writability are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        AddBind(sourceMemberFactory, targetMemberFactory, mapper);
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property. If the source value is default, the value from <paramref name="fallbackFactory"/> is used instead.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of both members.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Name</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Name</c>.</param>
    /// <param name="fallbackFactory">Creates the value to use when the source value is default. It is called each time a default value is found.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// "Default" means <c>default(TSourceMember)</c>. That is <c>null</c> for reference types, <c>0</c> or <c>false</c> for value types, and it does not include an empty string.
    /// The selector rules, target writability and the two type requirements are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="fallbackFactory"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TSourceMember>> targetMemberFactory,
        Func<TSourceMember> fallbackFactory
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(fallbackFactory);

        AddBind(sourceMemberFactory, targetMemberFactory, value => IsDefault(value) ? fallbackFactory() : value);
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property, converting it with the given mapper. If the source value is default, the value from <paramref name="fallbackFactory"/> is used instead.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Id</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Name</c>.</param>
    /// <param name="mapper">Converts the value to the type of the target member.</param>
    /// <param name="fallbackFactory">Creates the value to use when the source value is default. It is called each time a default value is found.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The fallback replaces the source value before <paramref name="mapper"/> runs, so the mapper also converts the fallback value.
    /// For example, with <c>Bind(s => s.Id, t => t.Name, id => "#" + id, () => 7)</c>, an <c>Id</c> of <c>0</c> produces <c>"#7"</c>.
    /// The selector rules and target writability are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector, <paramref name="mapper"/> or <paramref name="fallbackFactory"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember, TTargetMember> mapper,
        Func<TSourceMember> fallbackFactory
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);
        ArgumentNullException.ThrowIfNull(fallbackFactory);

        AddBind(sourceMemberFactory, targetMemberFactory, value => mapper(IsDefault(value) ? fallbackFactory() : value));
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property. If the source value is default, <paramref name="fallback"/> is used instead.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of both members.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Count</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Count</c>.</param>
    /// <param name="fallback">The value to use when the source value is default.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// "Default" means <c>default(TSourceMember)</c>. That is <c>null</c> for reference types, <c>0</c> or <c>false</c> for value types, and it does not include an empty string.
    /// The selector rules, target writability and the two type requirements are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TSourceMember>> targetMemberFactory,
        TSourceMember fallback
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);

        AddBind(sourceMemberFactory, targetMemberFactory, value => IsDefault(value) ? fallback : value);
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property, converting it with the given mapper. If the source value is default, <paramref name="fallback"/> is used instead.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Id</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Name</c>.</param>
    /// <param name="mapper">Converts the value to the type of the target member.</param>
    /// <param name="fallback">The value to use when the source value is default. The mapper converts it like any other value.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The fallback replaces the source value before <paramref name="mapper"/> runs, so the mapper also converts the fallback value.
    /// The selector rules and target writability are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember, TTargetMember> mapper,
        TSourceMember fallback
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        AddBind(sourceMemberFactory, targetMemberFactory, value => mapper(IsDefault(value) ? fallback : value));
        return this;
    }

    /// <summary>
    /// Copies the value of a source field or property onto a target field or property by mapping it with a nested mapper.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member. It must be a class.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member. It must be a class.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Address</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.Address</c>.</param>
    /// <param name="nestedMapper">Maps the source member to the type of the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// A <c>null</c> source member produces a <c>null</c> target member, and <paramref name="nestedMapper"/> is not called for it. Otherwise the nested mapper creates a new target member for each mapped object, as <c>Map</c> does.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="nestedMapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceMember, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        ObjectMapper<TSourceMember, TTargetMember> nestedMapper
    )
        where TSourceMember : class?
        where TTargetMember : class?
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(nestedMapper);

        // A null source member must stay null. The mapping function returns TTargetMember, which is not annotated as nullable here, so the null is forgiven.
        AddBind<TSourceMember, TTargetMember>(sourceMemberFactory, targetMemberFactory, value => value is null ? null! : nestedMapper.Map(value));
        return this;
    }

    /// <summary>
    /// Copies a source sequence onto a target sequence by mapping each item with a nested mapper.
    /// </summary>
    /// <typeparam name="TSourceItem">The type of the items in the source sequence. It must be a class.</typeparam>
    /// <typeparam name="TTargetItem">The type of the items in the target sequence. It must be a class.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source sequence, for example <c>s => s.Orders</c>.</param>
    /// <param name="targetMemberFactory">Selects the target sequence, for example <c>t => t.Orders</c>.</param>
    /// <param name="itemMapper">Maps each source item to a target item. It is called once for every item, in order.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// A <c>null</c> source sequence produces a <c>null</c> target member. Otherwise every item is mapped in order and the results are stored in a new <see cref="List{T}"/>. A <c>null</c> item makes the mapping throw <see cref="ArgumentNullException"/>, as <c>MapAll</c> does.
    /// The target member must be able to hold a <see cref="List{T}"/>. Its type must be a base type of <c>List&lt;TTargetItem&gt;</c>, such as <c>IEnumerable&lt;TTargetItem&gt;</c>, <c>ICollection&lt;TTargetItem&gt;</c> or <c>List&lt;TTargetItem&gt;</c>. Arrays and other collection types are rejected.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload. The source selector may return any sequence type, for example a <c>List&lt;T&gt;</c> or an array.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="itemMapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, the target member is not writable, or its type cannot hold a <see cref="List{T}"/>.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Bind<TSourceItem, TTargetItem>(
        Expression<Func<TSourceClass, IEnumerable<TSourceItem>>> sourceMemberFactory,
        Expression<Func<TTargetClass, IEnumerable<TTargetItem>>> targetMemberFactory,
        ObjectMapper<TSourceItem, TTargetItem> itemMapper
    )
        where TSourceItem : class?
        where TTargetItem : class?
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(itemMapper);

        var getSource = CreateCollectionSourceGetter(sourceMemberFactory);
        var setTarget = CreateCollectionTargetSetter(targetMemberFactory);
        _binds.Add((source, target) =>
        {
            var items = getSource(source);
            setTarget(target, items?.Select(item => itemMapper.Map(item)).ToList());
        });
        return this;
    }

    /// <summary>
    /// Combines two source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member, for example <c>s => s.FirstName</c>.</param>
    /// <param name="sourceMember2Factory">Selects the second source member, for example <c>s => s.LastName</c>.</param>
    /// <param name="targetMemberFactory">Selects the target member, for example <c>t => t.FullName</c>.</param>
    /// <param name="mapper">Receives the two source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source))));
        return this;
    }

    /// <summary>
    /// Combines three source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the three source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source))));
        return this;
    }

    /// <summary>
    /// Combines four source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the four source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source))));
        return this;
    }

    /// <summary>
    /// Combines five source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the five source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source))));
        return this;
    }

    /// <summary>
    /// Combines six source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the six source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source))));
        return this;
    }

    /// <summary>
    /// Combines seven source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the seven source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source))));
        return this;
    }

    /// <summary>
    /// Combines eight source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the eight source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source))));
        return this;
    }

    /// <summary>
    /// Combines nine source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the nine source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source))));
        return this;
    }

    /// <summary>
    /// Combines ten source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the ten source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source))));
        return this;
    }

    /// <summary>
    /// Combines eleven source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the eleven source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source))));
        return this;
    }

    /// <summary>
    /// Combines twelve source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TSourceMember12">The type of the twelfth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="sourceMember12Factory">Selects the twelfth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the twelve source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TSourceClass, TSourceMember12>> sourceMember12Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(sourceMember12Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var getSource12 = CreateSourceGetter(sourceMember12Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source), getSource12(source))));
        return this;
    }

    /// <summary>
    /// Combines thirteen source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TSourceMember12">The type of the twelfth source member.</typeparam>
    /// <typeparam name="TSourceMember13">The type of the thirteenth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="sourceMember12Factory">Selects the twelfth source member.</param>
    /// <param name="sourceMember13Factory">Selects the thirteenth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the thirteen source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TSourceClass, TSourceMember12>> sourceMember12Factory,
        Expression<Func<TSourceClass, TSourceMember13>> sourceMember13Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(sourceMember12Factory);
        ArgumentNullException.ThrowIfNull(sourceMember13Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var getSource12 = CreateSourceGetter(sourceMember12Factory);
        var getSource13 = CreateSourceGetter(sourceMember13Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source), getSource12(source), getSource13(source))));
        return this;
    }

    /// <summary>
    /// Combines fourteen source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TSourceMember12">The type of the twelfth source member.</typeparam>
    /// <typeparam name="TSourceMember13">The type of the thirteenth source member.</typeparam>
    /// <typeparam name="TSourceMember14">The type of the fourteenth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="sourceMember12Factory">Selects the twelfth source member.</param>
    /// <param name="sourceMember13Factory">Selects the thirteenth source member.</param>
    /// <param name="sourceMember14Factory">Selects the fourteenth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the fourteen source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TSourceClass, TSourceMember12>> sourceMember12Factory,
        Expression<Func<TSourceClass, TSourceMember13>> sourceMember13Factory,
        Expression<Func<TSourceClass, TSourceMember14>> sourceMember14Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(sourceMember12Factory);
        ArgumentNullException.ThrowIfNull(sourceMember13Factory);
        ArgumentNullException.ThrowIfNull(sourceMember14Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var getSource12 = CreateSourceGetter(sourceMember12Factory);
        var getSource13 = CreateSourceGetter(sourceMember13Factory);
        var getSource14 = CreateSourceGetter(sourceMember14Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source), getSource12(source), getSource13(source), getSource14(source))));
        return this;
    }

    /// <summary>
    /// Combines fifteen source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TSourceMember12">The type of the twelfth source member.</typeparam>
    /// <typeparam name="TSourceMember13">The type of the thirteenth source member.</typeparam>
    /// <typeparam name="TSourceMember14">The type of the fourteenth source member.</typeparam>
    /// <typeparam name="TSourceMember15">The type of the fifteenth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="sourceMember12Factory">Selects the twelfth source member.</param>
    /// <param name="sourceMember13Factory">Selects the thirteenth source member.</param>
    /// <param name="sourceMember14Factory">Selects the fourteenth source member.</param>
    /// <param name="sourceMember15Factory">Selects the fifteenth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the fifteen source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TSourceMember15, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TSourceClass, TSourceMember12>> sourceMember12Factory,
        Expression<Func<TSourceClass, TSourceMember13>> sourceMember13Factory,
        Expression<Func<TSourceClass, TSourceMember14>> sourceMember14Factory,
        Expression<Func<TSourceClass, TSourceMember15>> sourceMember15Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TSourceMember15, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(sourceMember12Factory);
        ArgumentNullException.ThrowIfNull(sourceMember13Factory);
        ArgumentNullException.ThrowIfNull(sourceMember14Factory);
        ArgumentNullException.ThrowIfNull(sourceMember15Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var getSource12 = CreateSourceGetter(sourceMember12Factory);
        var getSource13 = CreateSourceGetter(sourceMember13Factory);
        var getSource14 = CreateSourceGetter(sourceMember14Factory);
        var getSource15 = CreateSourceGetter(sourceMember15Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source), getSource12(source), getSource13(source), getSource14(source), getSource15(source))));
        return this;
    }

    /// <summary>
    /// Combines sixteen source fields or properties into one target field or property.
    /// </summary>
    /// <typeparam name="TSourceMember1">The type of the first source member.</typeparam>
    /// <typeparam name="TSourceMember2">The type of the second source member.</typeparam>
    /// <typeparam name="TSourceMember3">The type of the third source member.</typeparam>
    /// <typeparam name="TSourceMember4">The type of the fourth source member.</typeparam>
    /// <typeparam name="TSourceMember5">The type of the fifth source member.</typeparam>
    /// <typeparam name="TSourceMember6">The type of the sixth source member.</typeparam>
    /// <typeparam name="TSourceMember7">The type of the seventh source member.</typeparam>
    /// <typeparam name="TSourceMember8">The type of the eighth source member.</typeparam>
    /// <typeparam name="TSourceMember9">The type of the ninth source member.</typeparam>
    /// <typeparam name="TSourceMember10">The type of the tenth source member.</typeparam>
    /// <typeparam name="TSourceMember11">The type of the eleventh source member.</typeparam>
    /// <typeparam name="TSourceMember12">The type of the twelfth source member.</typeparam>
    /// <typeparam name="TSourceMember13">The type of the thirteenth source member.</typeparam>
    /// <typeparam name="TSourceMember14">The type of the fourteenth source member.</typeparam>
    /// <typeparam name="TSourceMember15">The type of the fifteenth source member.</typeparam>
    /// <typeparam name="TSourceMember16">The type of the sixteenth source member.</typeparam>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="sourceMember1Factory">Selects the first source member.</param>
    /// <param name="sourceMember2Factory">Selects the second source member.</param>
    /// <param name="sourceMember3Factory">Selects the third source member.</param>
    /// <param name="sourceMember4Factory">Selects the fourth source member.</param>
    /// <param name="sourceMember5Factory">Selects the fifth source member.</param>
    /// <param name="sourceMember6Factory">Selects the sixth source member.</param>
    /// <param name="sourceMember7Factory">Selects the seventh source member.</param>
    /// <param name="sourceMember8Factory">Selects the eighth source member.</param>
    /// <param name="sourceMember9Factory">Selects the ninth source member.</param>
    /// <param name="sourceMember10Factory">Selects the tenth source member.</param>
    /// <param name="sourceMember11Factory">Selects the eleventh source member.</param>
    /// <param name="sourceMember12Factory">Selects the twelfth source member.</param>
    /// <param name="sourceMember13Factory">Selects the thirteenth source member.</param>
    /// <param name="sourceMember14Factory">Selects the fourteenth source member.</param>
    /// <param name="sourceMember15Factory">Selects the fifteenth source member.</param>
    /// <param name="sourceMember16Factory">Selects the sixteenth source member.</param>
    /// <param name="targetMemberFactory">Selects the target member.</param>
    /// <param name="mapper">Receives the sixteen source values, in the order given, and returns the value for the target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper is called for every mapped object. Source values are passed through unchanged, so default values are not replaced and no fallback applies.
    /// Selector and target rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or the target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindConverging<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TSourceMember15, TSourceMember16, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember1>> sourceMember1Factory,
        Expression<Func<TSourceClass, TSourceMember2>> sourceMember2Factory,
        Expression<Func<TSourceClass, TSourceMember3>> sourceMember3Factory,
        Expression<Func<TSourceClass, TSourceMember4>> sourceMember4Factory,
        Expression<Func<TSourceClass, TSourceMember5>> sourceMember5Factory,
        Expression<Func<TSourceClass, TSourceMember6>> sourceMember6Factory,
        Expression<Func<TSourceClass, TSourceMember7>> sourceMember7Factory,
        Expression<Func<TSourceClass, TSourceMember8>> sourceMember8Factory,
        Expression<Func<TSourceClass, TSourceMember9>> sourceMember9Factory,
        Expression<Func<TSourceClass, TSourceMember10>> sourceMember10Factory,
        Expression<Func<TSourceClass, TSourceMember11>> sourceMember11Factory,
        Expression<Func<TSourceClass, TSourceMember12>> sourceMember12Factory,
        Expression<Func<TSourceClass, TSourceMember13>> sourceMember13Factory,
        Expression<Func<TSourceClass, TSourceMember14>> sourceMember14Factory,
        Expression<Func<TSourceClass, TSourceMember15>> sourceMember15Factory,
        Expression<Func<TSourceClass, TSourceMember16>> sourceMember16Factory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember1, TSourceMember2, TSourceMember3, TSourceMember4, TSourceMember5, TSourceMember6, TSourceMember7, TSourceMember8, TSourceMember9, TSourceMember10, TSourceMember11, TSourceMember12, TSourceMember13, TSourceMember14, TSourceMember15, TSourceMember16, TTargetMember> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMember1Factory);
        ArgumentNullException.ThrowIfNull(sourceMember2Factory);
        ArgumentNullException.ThrowIfNull(sourceMember3Factory);
        ArgumentNullException.ThrowIfNull(sourceMember4Factory);
        ArgumentNullException.ThrowIfNull(sourceMember5Factory);
        ArgumentNullException.ThrowIfNull(sourceMember6Factory);
        ArgumentNullException.ThrowIfNull(sourceMember7Factory);
        ArgumentNullException.ThrowIfNull(sourceMember8Factory);
        ArgumentNullException.ThrowIfNull(sourceMember9Factory);
        ArgumentNullException.ThrowIfNull(sourceMember10Factory);
        ArgumentNullException.ThrowIfNull(sourceMember11Factory);
        ArgumentNullException.ThrowIfNull(sourceMember12Factory);
        ArgumentNullException.ThrowIfNull(sourceMember13Factory);
        ArgumentNullException.ThrowIfNull(sourceMember14Factory);
        ArgumentNullException.ThrowIfNull(sourceMember15Factory);
        ArgumentNullException.ThrowIfNull(sourceMember16Factory);
        ArgumentNullException.ThrowIfNull(targetMemberFactory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource1 = CreateSourceGetter(sourceMember1Factory);
        var getSource2 = CreateSourceGetter(sourceMember2Factory);
        var getSource3 = CreateSourceGetter(sourceMember3Factory);
        var getSource4 = CreateSourceGetter(sourceMember4Factory);
        var getSource5 = CreateSourceGetter(sourceMember5Factory);
        var getSource6 = CreateSourceGetter(sourceMember6Factory);
        var getSource7 = CreateSourceGetter(sourceMember7Factory);
        var getSource8 = CreateSourceGetter(sourceMember8Factory);
        var getSource9 = CreateSourceGetter(sourceMember9Factory);
        var getSource10 = CreateSourceGetter(sourceMember10Factory);
        var getSource11 = CreateSourceGetter(sourceMember11Factory);
        var getSource12 = CreateSourceGetter(sourceMember12Factory);
        var getSource13 = CreateSourceGetter(sourceMember13Factory);
        var getSource14 = CreateSourceGetter(sourceMember14Factory);
        var getSource15 = CreateSourceGetter(sourceMember15Factory);
        var getSource16 = CreateSourceGetter(sourceMember16Factory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource1(source), getSource2(source), getSource3(source), getSource4(source), getSource5(source), getSource6(source), getSource7(source), getSource8(source), getSource9(source), getSource10(source), getSource11(source), getSource12(source), getSource13(source), getSource14(source), getSource15(source), getSource16(source))));
        return this;
    }

    /// <summary>
    /// Splits one source field or property into two target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member, for example <c>t => t.EmailLocal</c>.</param>
    /// <param name="targetMember2Factory">Selects the second target member, for example <c>t => t.EmailDomain</c>.</param>
    /// <param name="mapper">Converts the source value into a tuple. The first item is written to the first target member and the second item to the second target member.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and both target members receive its result. Both target members must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into three target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 3 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into four target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 4 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into five target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 5 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into six target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 6 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into seven target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 7 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into eight target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 8 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into nine target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 9 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into ten target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 10 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into eleven target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 11 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into twelve target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <typeparam name="TTargetMember12">The type of the twelfth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="targetMember12Factory">Selects the twelfth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 12 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Expression<Func<TTargetClass, TTargetMember12>> targetMember12Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMember12Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        var setTarget12 = CreateTargetSetter(targetMember12Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11, value12) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
            setTarget12(target, value12);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into thirteen target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <typeparam name="TTargetMember12">The type of the twelfth target member.</typeparam>
    /// <typeparam name="TTargetMember13">The type of the thirteenth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="targetMember12Factory">Selects the twelfth target member.</param>
    /// <param name="targetMember13Factory">Selects the thirteenth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 13 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Expression<Func<TTargetClass, TTargetMember12>> targetMember12Factory,
        Expression<Func<TTargetClass, TTargetMember13>> targetMember13Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMember12Factory);
        ArgumentNullException.ThrowIfNull(targetMember13Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        var setTarget12 = CreateTargetSetter(targetMember12Factory);
        var setTarget13 = CreateTargetSetter(targetMember13Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11, value12, value13) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
            setTarget12(target, value12);
            setTarget13(target, value13);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into fourteen target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <typeparam name="TTargetMember12">The type of the twelfth target member.</typeparam>
    /// <typeparam name="TTargetMember13">The type of the thirteenth target member.</typeparam>
    /// <typeparam name="TTargetMember14">The type of the fourteenth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="targetMember12Factory">Selects the twelfth target member.</param>
    /// <param name="targetMember13Factory">Selects the thirteenth target member.</param>
    /// <param name="targetMember14Factory">Selects the fourteenth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 14 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Expression<Func<TTargetClass, TTargetMember12>> targetMember12Factory,
        Expression<Func<TTargetClass, TTargetMember13>> targetMember13Factory,
        Expression<Func<TTargetClass, TTargetMember14>> targetMember14Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMember12Factory);
        ArgumentNullException.ThrowIfNull(targetMember13Factory);
        ArgumentNullException.ThrowIfNull(targetMember14Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        var setTarget12 = CreateTargetSetter(targetMember12Factory);
        var setTarget13 = CreateTargetSetter(targetMember13Factory);
        var setTarget14 = CreateTargetSetter(targetMember14Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11, value12, value13, value14) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
            setTarget12(target, value12);
            setTarget13(target, value13);
            setTarget14(target, value14);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into fifteen target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <typeparam name="TTargetMember12">The type of the twelfth target member.</typeparam>
    /// <typeparam name="TTargetMember13">The type of the thirteenth target member.</typeparam>
    /// <typeparam name="TTargetMember14">The type of the fourteenth target member.</typeparam>
    /// <typeparam name="TTargetMember15">The type of the fifteenth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="targetMember12Factory">Selects the twelfth target member.</param>
    /// <param name="targetMember13Factory">Selects the thirteenth target member.</param>
    /// <param name="targetMember14Factory">Selects the fourteenth target member.</param>
    /// <param name="targetMember15Factory">Selects the fifteenth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 15 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14, TTargetMember15>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Expression<Func<TTargetClass, TTargetMember12>> targetMember12Factory,
        Expression<Func<TTargetClass, TTargetMember13>> targetMember13Factory,
        Expression<Func<TTargetClass, TTargetMember14>> targetMember14Factory,
        Expression<Func<TTargetClass, TTargetMember15>> targetMember15Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14, TTargetMember15)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMember12Factory);
        ArgumentNullException.ThrowIfNull(targetMember13Factory);
        ArgumentNullException.ThrowIfNull(targetMember14Factory);
        ArgumentNullException.ThrowIfNull(targetMember15Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        var setTarget12 = CreateTargetSetter(targetMember12Factory);
        var setTarget13 = CreateTargetSetter(targetMember13Factory);
        var setTarget14 = CreateTargetSetter(targetMember14Factory);
        var setTarget15 = CreateTargetSetter(targetMember15Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11, value12, value13, value14, value15) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
            setTarget12(target, value12);
            setTarget13(target, value13);
            setTarget14(target, value14);
            setTarget15(target, value15);
        });
        return this;
    }

    /// <summary>
    /// Splits one source field or property into sixteen target fields or properties.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <typeparam name="TTargetMember1">The type of the first target member.</typeparam>
    /// <typeparam name="TTargetMember2">The type of the second target member.</typeparam>
    /// <typeparam name="TTargetMember3">The type of the third target member.</typeparam>
    /// <typeparam name="TTargetMember4">The type of the fourth target member.</typeparam>
    /// <typeparam name="TTargetMember5">The type of the fifth target member.</typeparam>
    /// <typeparam name="TTargetMember6">The type of the sixth target member.</typeparam>
    /// <typeparam name="TTargetMember7">The type of the seventh target member.</typeparam>
    /// <typeparam name="TTargetMember8">The type of the eighth target member.</typeparam>
    /// <typeparam name="TTargetMember9">The type of the ninth target member.</typeparam>
    /// <typeparam name="TTargetMember10">The type of the tenth target member.</typeparam>
    /// <typeparam name="TTargetMember11">The type of the eleventh target member.</typeparam>
    /// <typeparam name="TTargetMember12">The type of the twelfth target member.</typeparam>
    /// <typeparam name="TTargetMember13">The type of the thirteenth target member.</typeparam>
    /// <typeparam name="TTargetMember14">The type of the fourteenth target member.</typeparam>
    /// <typeparam name="TTargetMember15">The type of the fifteenth target member.</typeparam>
    /// <typeparam name="TTargetMember16">The type of the sixteenth target member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member, for example <c>s => s.Email</c>.</param>
    /// <param name="targetMember1Factory">Selects the first target member.</param>
    /// <param name="targetMember2Factory">Selects the second target member.</param>
    /// <param name="targetMember3Factory">Selects the third target member.</param>
    /// <param name="targetMember4Factory">Selects the fourth target member.</param>
    /// <param name="targetMember5Factory">Selects the fifth target member.</param>
    /// <param name="targetMember6Factory">Selects the sixth target member.</param>
    /// <param name="targetMember7Factory">Selects the seventh target member.</param>
    /// <param name="targetMember8Factory">Selects the eighth target member.</param>
    /// <param name="targetMember9Factory">Selects the ninth target member.</param>
    /// <param name="targetMember10Factory">Selects the tenth target member.</param>
    /// <param name="targetMember11Factory">Selects the eleventh target member.</param>
    /// <param name="targetMember12Factory">Selects the twelfth target member.</param>
    /// <param name="targetMember13Factory">Selects the thirteenth target member.</param>
    /// <param name="targetMember14Factory">Selects the fourteenth target member.</param>
    /// <param name="targetMember15Factory">Selects the fifteenth target member.</param>
    /// <param name="targetMember16Factory">Selects the sixteenth target member.</param>
    /// <param name="mapper">Converts the source value into a tuple of 16 items. Item 1 is written to the first target member, item 2 to the second, and so on.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The mapper runs once per mapped object, and every target member receives its item from the result. Every target member must be writable, and each must be bound or ignored only once.
    /// The selector rules are the same as for the two-argument <c>Bind</c> overload.
    /// </remarks>
    /// <exception cref="ArgumentNullException">A selector or <paramref name="mapper"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">
    /// A selector is not a field or property accessed directly on its parameter, or a target member is not writable.
    /// </exception>
    /// <exception cref="InvalidOperationException">A target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> BindDiverging<TSourceMember, TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14, TTargetMember15, TTargetMember16>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember1>> targetMember1Factory,
        Expression<Func<TTargetClass, TTargetMember2>> targetMember2Factory,
        Expression<Func<TTargetClass, TTargetMember3>> targetMember3Factory,
        Expression<Func<TTargetClass, TTargetMember4>> targetMember4Factory,
        Expression<Func<TTargetClass, TTargetMember5>> targetMember5Factory,
        Expression<Func<TTargetClass, TTargetMember6>> targetMember6Factory,
        Expression<Func<TTargetClass, TTargetMember7>> targetMember7Factory,
        Expression<Func<TTargetClass, TTargetMember8>> targetMember8Factory,
        Expression<Func<TTargetClass, TTargetMember9>> targetMember9Factory,
        Expression<Func<TTargetClass, TTargetMember10>> targetMember10Factory,
        Expression<Func<TTargetClass, TTargetMember11>> targetMember11Factory,
        Expression<Func<TTargetClass, TTargetMember12>> targetMember12Factory,
        Expression<Func<TTargetClass, TTargetMember13>> targetMember13Factory,
        Expression<Func<TTargetClass, TTargetMember14>> targetMember14Factory,
        Expression<Func<TTargetClass, TTargetMember15>> targetMember15Factory,
        Expression<Func<TTargetClass, TTargetMember16>> targetMember16Factory,
        Func<TSourceMember, (TTargetMember1, TTargetMember2, TTargetMember3, TTargetMember4, TTargetMember5, TTargetMember6, TTargetMember7, TTargetMember8, TTargetMember9, TTargetMember10, TTargetMember11, TTargetMember12, TTargetMember13, TTargetMember14, TTargetMember15, TTargetMember16)> mapper
    )
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);
        ArgumentNullException.ThrowIfNull(targetMember1Factory);
        ArgumentNullException.ThrowIfNull(targetMember2Factory);
        ArgumentNullException.ThrowIfNull(targetMember3Factory);
        ArgumentNullException.ThrowIfNull(targetMember4Factory);
        ArgumentNullException.ThrowIfNull(targetMember5Factory);
        ArgumentNullException.ThrowIfNull(targetMember6Factory);
        ArgumentNullException.ThrowIfNull(targetMember7Factory);
        ArgumentNullException.ThrowIfNull(targetMember8Factory);
        ArgumentNullException.ThrowIfNull(targetMember9Factory);
        ArgumentNullException.ThrowIfNull(targetMember10Factory);
        ArgumentNullException.ThrowIfNull(targetMember11Factory);
        ArgumentNullException.ThrowIfNull(targetMember12Factory);
        ArgumentNullException.ThrowIfNull(targetMember13Factory);
        ArgumentNullException.ThrowIfNull(targetMember14Factory);
        ArgumentNullException.ThrowIfNull(targetMember15Factory);
        ArgumentNullException.ThrowIfNull(targetMember16Factory);
        ArgumentNullException.ThrowIfNull(mapper);

        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget1 = CreateTargetSetter(targetMember1Factory);
        var setTarget2 = CreateTargetSetter(targetMember2Factory);
        var setTarget3 = CreateTargetSetter(targetMember3Factory);
        var setTarget4 = CreateTargetSetter(targetMember4Factory);
        var setTarget5 = CreateTargetSetter(targetMember5Factory);
        var setTarget6 = CreateTargetSetter(targetMember6Factory);
        var setTarget7 = CreateTargetSetter(targetMember7Factory);
        var setTarget8 = CreateTargetSetter(targetMember8Factory);
        var setTarget9 = CreateTargetSetter(targetMember9Factory);
        var setTarget10 = CreateTargetSetter(targetMember10Factory);
        var setTarget11 = CreateTargetSetter(targetMember11Factory);
        var setTarget12 = CreateTargetSetter(targetMember12Factory);
        var setTarget13 = CreateTargetSetter(targetMember13Factory);
        var setTarget14 = CreateTargetSetter(targetMember14Factory);
        var setTarget15 = CreateTargetSetter(targetMember15Factory);
        var setTarget16 = CreateTargetSetter(targetMember16Factory);
        _binds.Add((source, target) =>
        {
            var (value1, value2, value3, value4, value5, value6, value7, value8, value9, value10, value11, value12, value13, value14, value15, value16) = mapper(getSource(source));
            setTarget1(target, value1);
            setTarget2(target, value2);
            setTarget3(target, value3);
            setTarget4(target, value4);
            setTarget5(target, value5);
            setTarget6(target, value6);
            setTarget7(target, value7);
            setTarget8(target, value8);
            setTarget9(target, value9);
            setTarget10(target, value10);
            setTarget11(target, value11);
            setTarget12(target, value12);
            setTarget13(target, value13);
            setTarget14(target, value14);
            setTarget15(target, value15);
            setTarget16(target, value16);
        });
        return this;
    }

    /// <summary>
    /// Marks a target field or property as handled without binding it. Use this together with <see cref="UnhandledMemberOptions"/>.
    /// </summary>
    /// <typeparam name="TTargetMember">The type of the target member.</typeparam>
    /// <param name="targetMemberFactory">Selects the target member to ignore, for example <c>t => t.Extra</c>.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// An ignored target member is not written by <c>Map</c>, so it keeps the value its constructor gave it. It is not checked by <c>ThrowOnUnhandledTargetMember</c>, and it is not auto-mapped.
    /// If the source and target classes both have a member with the same name, a lambda such as <c>t => t.Name</c> matches both <c>Ignore</c> overloads and does not compile. Give the lambda parameter an explicit type instead, for example <c>Ignore((CustomerViewModel t) => t.Name)</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="targetMemberFactory"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">The selector is not a field or property accessed directly on its parameter.</exception>
    /// <exception cref="InvalidOperationException">The target member was already bound or ignored.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Ignore<TTargetMember>(Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory)
    {
        ArgumentNullException.ThrowIfNull(targetMemberFactory);

        RegisterTargetMember(GetMember(targetMemberFactory));
        return this;
    }

    /// <summary>
    /// Marks a source field or property as handled without reading it. Use this together with <see cref="UnhandledMemberOptions"/>.
    /// </summary>
    /// <typeparam name="TSourceMember">The type of the source member.</typeparam>
    /// <param name="sourceMemberFactory">Selects the source member to ignore, for example <c>s => s.Id</c>.</param>
    /// <returns>This mapper, so that calls can be chained.</returns>
    /// <remarks>
    /// The source member is never read. It is not checked by <c>ThrowOnUnhandledSourceMember</c>, and it is not used for auto-mapping.
    /// If the source and target classes both have a member with the same name, a lambda such as <c>s => s.Name</c> matches both <c>Ignore</c> overloads and does not compile. Give the lambda parameter an explicit type instead, for example <c>Ignore((Customer s) => s.Name)</c>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="sourceMemberFactory"/> is <c>null</c>.</exception>
    /// <exception cref="ArgumentException">The selector is not a field or property accessed directly on its parameter.</exception>
    public ObjectMapper<TSourceClass, TTargetClass> Ignore<TSourceMember>(Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory)
    {
        ArgumentNullException.ThrowIfNull(sourceMemberFactory);

        RegisterSourceMember(GetMember(sourceMemberFactory));
        return this;
    }

    // Entrypoint called by all other public .Bind functions. Will need to be extended / changed.
    // Actual object conversion should be fast so move everything possible (caching or members, validation etc.) into the mapper setup instead.
    private void AddBind<TSourceMember, TTargetMember>(
        Expression<Func<TSourceClass, TSourceMember>> sourceMemberFactory,
        Expression<Func<TTargetClass, TTargetMember>> targetMemberFactory,
        Func<TSourceMember, TTargetMember> mapper
    )
    {
        var getSource = CreateSourceGetter(sourceMemberFactory);
        var setTarget = CreateTargetSetter(targetMemberFactory);
        _binds.Add((source, target) => setTarget(target, mapper(getSource(source))));
    }

    private Func<TSourceClass, TMember> CreateSourceGetter<TMember>(Expression<Func<TSourceClass, TMember>> sourceMemberFactory)
    {
        RegisterSourceMember(GetMember(sourceMemberFactory));
        return sourceMemberFactory.Compile();
    }

    private Action<TTargetClass, TMember> CreateTargetSetter<TMember>(Expression<Func<TTargetClass, TMember>> targetMemberFactory)
    {
        var targetMember = GetMember(targetMemberFactory);
        if (!CommonMemberInfo.IsWritable(targetMember))
            ThrowHelper.ThrowMemberNotWritable(targetMember);
        RegisterTargetMember(targetMember);

        var target = Expression.Parameter(typeof(TTargetClass), "target");
        var value = Expression.Parameter(typeof(TMember), "value");
        var assign = Expression.Assign(Expression.MakeMemberAccess(target, targetMember), value);
        return Expression.Lambda<Action<TTargetClass, TMember>>(assign, target, value).Compile();
    }

    private static MemberInfo GetMember(LambdaExpression memberFactory)
    {
        var memberExpression = memberFactory.Body as MemberExpression;
        if (memberExpression is null)
            ThrowHelper.ThrowNoMemberExpression(memberFactory.Body);
        if (memberExpression.Expression is not ParameterExpression)
            ThrowHelper.ThrowMemberNotDirectlyAccessed(memberFactory.Body);
        if (!IsValidMemberType(memberExpression.Member.MemberType))
            ThrowHelper.ThrowMemberNoFieldOrProperty(memberExpression.Member);

        return memberExpression.Member;
    }

    private void RegisterSourceMember(MemberInfo memberInfo)
        => _mappedSourceMembers.Add(memberInfo.Name);

    private void RegisterTargetMember(MemberInfo memberInfo)
    {
        if (!_mappedTargetMembers.Add(memberInfo.Name))
            ThrowHelper.ThrowMemberAlreadyMapped(memberInfo);
    }

    private static bool IsDefault<TMember>(TMember value)
        => EqualityComparer<TMember>.Default.Equals(value, default);

    private static bool IsValidMemberType(MemberTypes memberType)
        => memberType == MemberTypes.Field || memberType == MemberTypes.Property;

    private Func<TSourceClass, IEnumerable<TItem>> CreateCollectionSourceGetter<TItem>(Expression<Func<TSourceClass, IEnumerable<TItem>>> sourceMemberFactory)
    {
        RegisterSourceMember(GetMember(WithoutReferenceConversion(sourceMemberFactory)));
        return sourceMemberFactory.Compile();
    }

    private Action<TTargetClass, List<TItem>?> CreateCollectionTargetSetter<TItem>(Expression<Func<TTargetClass, IEnumerable<TItem>>> targetMemberFactory)
    {
        var targetMember = GetMember(WithoutReferenceConversion(targetMemberFactory));
        if (!CommonMemberInfo.IsWritable(targetMember))
            ThrowHelper.ThrowMemberNotWritable(targetMember);
        if (!GetMemberType(targetMember).IsAssignableFrom(typeof(List<TItem>)))
            ThrowHelper.ThrowMemberNotAssignableFromList(targetMember);
        RegisterTargetMember(targetMember);

        var target = Expression.Parameter(typeof(TTargetClass), "target");
        var value = Expression.Parameter(typeof(List<TItem>), "value");
        var assign = Expression.Assign(Expression.MakeMemberAccess(target, targetMember), value);
        return Expression.Lambda<Action<TTargetClass, List<TItem>?>>(assign, target, value).Compile();
    }

    // The compiler adds a Convert node when a collection member such as List<T> is selected as IEnumerable<T>.
    // The node is removed only for the member lookup so that the selector itself still compiles.
    private static LambdaExpression WithoutReferenceConversion(LambdaExpression memberFactory)
        => memberFactory.Body is UnaryExpression { NodeType: ExpressionType.Convert } conversion
            ? Expression.Lambda(conversion.Operand, memberFactory.Parameters)
            : memberFactory;

    private static Type GetMemberType(MemberInfo memberInfo)
        => memberInfo is PropertyInfo property ? property.PropertyType : ((FieldInfo)memberInfo).FieldType;

    /// <summary>
    /// Maps a single source object onto a new target object.
    /// </summary>
    /// <param name="source">The object to read values from. It is not modified.</param>
    /// <returns>A new <typeparamref name="TTargetClass"/> instance, populated by all bindings.</returns>
    /// <remarks>
    /// A new target is created on each call using its parameterless constructor, so results are never shared between calls.
    /// Bindings run in the order they were registered, and automatic bindings run last. Null values are copied as they are, unless a fallback is configured.
    /// The mapper itself is not changed by <c>Map</c>, so one instance can be reused for many objects.
    /// To update an existing target instead of creating a new one, use <see cref="Map(TSourceClass, TTargetClass)"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>.</exception>
    public TTargetClass Map(TSourceClass source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Map(source, _createTarget());
    }

    /// <summary>
    /// Maps a source object onto an existing target object.
    /// </summary>
    /// <param name="source">The object to read values from. It is not modified.</param>
    /// <param name="target">The object to update. Its bound members are overwritten in place.</param>
    /// <returns><paramref name="target"/>, the same instance that was passed in.</returns>
    /// <remarks>
    /// Use this overload to update an object that is already in use, such as an entity that was loaded earlier, instead of creating a new one.
    /// Only the bound members are written. Ignored members and members without a binding keep the values that <paramref name="target"/> already has.
    /// Bindings run in the same order as in <c>Map(TSourceClass)</c>. Null values are copied as they are, unless a fallback is configured.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> or <paramref name="target"/> is <c>null</c>.</exception>
    public TTargetClass Map(TSourceClass source, TTargetClass target)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);

        foreach (var bind in _binds)
            bind(source, target);
        return target;
    }

    /// <summary>
    /// Maps one or more source objects onto new target objects.
    /// </summary>
    /// <param name="source">The objects to map.</param>
    /// <returns>One new target per source object, in the same order.</returns>
    /// <remarks>
    /// The result is created immediately, so no work is deferred. Each target is created as described in <see cref="Map(TSourceClass)"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>, or it contains a <c>null</c> element.</exception>
    public IEnumerable<TTargetClass> MapAll(params TSourceClass[] source)
        => MapAll((IEnumerable<TSourceClass>)source);

    /// <summary>
    /// Maps every source object in the sequence onto new target objects.
    /// </summary>
    /// <param name="source">The objects to map.</param>
    /// <returns>One new target per source object, in the same order.</returns>
    /// <remarks>
    /// The sequence is enumerated immediately, not lazily, and all targets are created before the method returns.
    /// Each target is created as described in <see cref="Map(TSourceClass)"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is <c>null</c>, or it contains a <c>null</c> element.</exception>
    public IEnumerable<TTargetClass> MapAll(IEnumerable<TSourceClass> source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return source.Select(Map).ToList();
    }
}
