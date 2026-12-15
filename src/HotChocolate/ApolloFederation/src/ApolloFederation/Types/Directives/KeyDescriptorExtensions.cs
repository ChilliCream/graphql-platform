namespace HotChocolate.ApolloFederation.Types;

public static class KeyDescriptorExtensions
{
    /// <summary>
    /// <para>
    /// Applies the @key directive which is used to indicate a combination of fields that can be used to uniquely
    /// identify and fetch an object or interface. The specified field set can represent single field (e.g. "id"),
    /// multiple fields (e.g. "id name") or nested selection sets (e.g. "id user { name }"). Multiple keys can
    /// be specified on a target type.
    /// </para>
    /// <para>
    /// Keys can be marked as non-resolvable which indicates to router that given entity should never be
    /// resolved within given subgraph. This allows your subgraph to still reference target entity without
    /// contributing any fields to it.
    /// </para>
    /// <example>
    /// type Foo @key(fields: "id") {
    ///   id: ID!
    ///   field: String
    ///   bars: [Bar!]!
    /// }
    ///
    /// type Bar @key(fields: "id", resolvable: false) {
    ///   id: ID!
    /// }
    /// </example>
    /// </summary>
    /// <param name="descriptor">
    /// The object type descriptor on which this directive shall be annotated.
    /// </param>
    /// <param name="fieldSet">
    /// The field set that describes the key.
    /// Grammatically, a field set is a selection set minus the braces.
    /// </param>
    /// <param name="resolvable">
    /// Boolean flag to indicate whether this entity is resolvable locally.
    /// </param>
    /// <returns>The entity resolver descriptor.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="fieldSet"/> is <c>null</c> or <see cref="string.Empty"/>.
    /// </exception>
    public static IEntityResolverDescriptor<IObjectTypeDescriptor> Key(
        this IObjectTypeDescriptor descriptor,
        string fieldSet,
        bool resolvable = true)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrEmpty(fieldSet);

        descriptor.Directive(new KeyDirective(fieldSet, resolvable));
        return new EntityResolverDescriptor.Object<object>(descriptor);
    }

    /// <summary>
    /// Adds the @key directive which is used to indicate a combination of fields that can be used to uniquely
    /// identify and fetch an object or interface. The specified field set can represent single field (e.g. "id"),
    /// multiple fields (e.g. "id name") or nested selection sets (e.g. "id user { name }"). Multiple keys can
    /// be specified on a target type.
    /// <example>
    /// type Foo @key(fields: "id") {
    ///   id: ID!
    ///   field: String
    /// }
    /// </example>
    /// </summary>
    /// <param name="descriptor">
    /// The object type descriptor on which this directive shall be annotated.
    /// </param>
    /// <param name="fieldSet">
    /// The field set that describes the key.
    /// Grammatically, a field set is a selection set minus the braces.
    /// </param>
    /// <param name="resolvable">
    /// Boolean flag to indicate whether this entity is resolvable locally.
    /// </param>
    /// <returns>The entity resolver descriptor.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="fieldSet"/> is <c>null</c> or <see cref="string.Empty"/>.
    /// </exception>
    public static IEntityResolverDescriptor<T, IObjectTypeDescriptor> Key<T>(
        this IObjectTypeDescriptor<T> descriptor,
        string fieldSet,
        bool resolvable = true)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrEmpty(fieldSet);

        descriptor.Directive(new KeyDirective(fieldSet, resolvable));

        return new EntityResolverDescriptor.Object<T>(descriptor);
    }

    /// <summary>
    /// <para>
    /// Applies the @key directive which is used to indicate a combination of fields that can be used to uniquely
    /// identify and fetch an object or interface. The specified field set can represent single field (e.g. "id"),
    /// multiple fields (e.g. "id name") or nested selection sets (e.g. "id user { name }"). Multiple keys can
    /// be specified on a target type.
    /// </para>
    /// <para>
    /// Keys can be marked as non-resolvable which indicates to router that given entity should never be
    /// resolved within given subgraph. This allows your subgraph to still reference target entity without
    /// contributing any fields to it.
    /// </para>
    /// <example>
    /// type Foo @key(fields: "id") {
    ///   id: ID!
    ///   field: String
    ///   bars: [Bar!]!
    /// }
    ///
    /// type Bar @key(fields: "id", resolvable: true) {
    ///   id: ID!
    /// }
    /// </example>
    /// </summary>
    /// <param name="descriptor">
    /// The object type descriptor on which this directive shall be annotated.
    /// </param>
    /// <param name="fieldSet">
    /// The field set that describes the key.
    /// Grammatically, a field set is a selection set minus the braces.
    /// </param>
    /// <param name="resolvable">
    /// Boolean flag to indicate whether this entity is resolvable locally.
    /// </param>
    /// <returns>The entity resolver descriptor.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="fieldSet"/> is <c>null</c> or <see cref="string.Empty"/>.
    /// </exception>
    public static IEntityResolverDescriptor<IInterfaceTypeDescriptor> Key(
        this IInterfaceTypeDescriptor descriptor,
        string fieldSet,
        bool resolvable = true)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrEmpty(fieldSet);

        descriptor.Directive(new KeyDirective(fieldSet, resolvable));
        return new EntityResolverDescriptor.Interface<object>(descriptor);
    }

    /// <summary>
    /// Adds the @key directive which is used to indicate a combination of fields that can be used to uniquely
    /// identify and fetch an object or interface. The specified field set can represent single field (e.g. "id"),
    /// multiple fields (e.g. "id name") or nested selection sets (e.g. "id user { name }"). Multiple keys can
    /// be specified on a target type.
    /// <example>
    /// type Foo @key(fields: "id") {
    ///   id: ID!
    ///   field: String
    /// }
    /// </example>
    /// </summary>
    /// <param name="descriptor">
    /// The object type descriptor on which this directive shall be annotated.
    /// </param>
    /// <param name="fieldSet">
    /// The field set that describes the key.
    /// Grammatically, a field set is a selection set minus the braces.
    /// </param>
    /// <param name="resolvable">
    /// Boolean flag to indicate whether this entity is resolvable locally.
    /// </param>
    /// <returns>The entity resolver descriptor.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="descriptor"/> is <c>null</c>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="fieldSet"/> is <c>null</c> or <see cref="string.Empty"/>.
    /// </exception>
    public static IEntityResolverDescriptor<T, IInterfaceTypeDescriptor> Key<T>(
        this IInterfaceTypeDescriptor<T> descriptor,
        string fieldSet,
        bool resolvable = true)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentException.ThrowIfNullOrEmpty(fieldSet);

        descriptor.Directive(new KeyDirective(fieldSet, resolvable));

        return new EntityResolverDescriptor.Interface<T>(descriptor);
    }
}
