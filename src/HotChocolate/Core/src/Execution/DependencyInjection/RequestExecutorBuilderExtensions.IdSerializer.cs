using System;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types.Relay;
using Microsoft.Extensions.DependencyInjection.Extensions;

// ReSharper disable once CheckNamespace
namespace Microsoft.Extensions.DependencyInjection;

public static partial class RequestExecutorBuilderExtensions
{
    public static IServiceCollection AddIdSerializer(
        this IServiceCollection services,
        bool includeSchemaName = false)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        services.RemoveAll<IIdSerializer>();
        services.AddSingleton<IIdSerializer>(new IdSerializer(includeSchemaName));
        return services;
    }

    /// <summary>
    /// Adds the default node ID serializer with a maximum node ID length.
    /// </summary>
    /// <param name="services">
    /// The service collection.
    /// </param>
    /// <param name="maxIdLength">
    /// The maximum allowed length of a node ID, at least 128.
    /// </param>
    /// <param name="includeSchemaName">
    /// Specifies whether serialized IDs include the schema name.
    /// </param>
    /// <returns>
    /// Returns the service collection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="services"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxIdLength"/> is less than 128.
    /// </exception>
    public static IServiceCollection AddIdSerializer(
        this IServiceCollection services,
        int maxIdLength,
        bool includeSchemaName = false)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        var serializer = new IdSerializer(maxIdLength, includeSchemaName);

        services.RemoveAll<IIdSerializer>();
        services.AddSingleton<IIdSerializer>(serializer);
        return services;
    }

    public static IServiceCollection AddIdSerializer<T>(
        this IServiceCollection services)
        where T : class, IIdSerializer
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        services.RemoveAll<IIdSerializer>();
        services.AddSingleton<IIdSerializer, T>();
        return services;
    }

    public static IServiceCollection AddIdSerializer(
        this IServiceCollection services,
        Func<IServiceProvider, IIdSerializer> factory)
    {
        if (services == null)
        {
            throw new ArgumentNullException(nameof(services));
        }

        if (factory == null)
        {
            throw new ArgumentNullException(nameof(factory));
        }

        services.RemoveAll<IIdSerializer>();
        services.AddSingleton(factory);
        return services;
    }

    public static IRequestExecutorBuilder AddIdSerializer(
        this IRequestExecutorBuilder builder,
        bool includeSchemaName = false)
    {
        if (builder == null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        builder.Services.AddIdSerializer(includeSchemaName);
        return builder;
    }

    /// <summary>
    /// Adds the default node ID serializer with a maximum node ID length.
    /// </summary>
    /// <param name="builder">
    /// The request executor builder.
    /// </param>
    /// <param name="maxIdLength">
    /// The maximum allowed length of a node ID, at least 128.
    /// </param>
    /// <param name="includeSchemaName">
    /// Specifies whether serialized IDs include the schema name.
    /// </param>
    /// <returns>
    /// Returns the request executor builder.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="builder"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="maxIdLength"/> is less than 128.
    /// </exception>
    public static IRequestExecutorBuilder AddIdSerializer(
        this IRequestExecutorBuilder builder,
        int maxIdLength,
        bool includeSchemaName = false)
    {
        if (builder == null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        builder.Services.AddIdSerializer(maxIdLength, includeSchemaName);
        return builder;
    }

    public static IRequestExecutorBuilder AddIdSerializer<T>(
        this IRequestExecutorBuilder builder)
        where T : class, IIdSerializer
    {
        if (builder == null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        builder.Services.AddIdSerializer<T>();
        return builder;
    }

    public static IRequestExecutorBuilder AddIdSerializer(
        this IRequestExecutorBuilder builder,
        Func<IServiceProvider, IIdSerializer> factory)
    {
        if (builder == null)
        {
            throw new ArgumentNullException(nameof(builder));
        }

        if (factory == null)
        {
            throw new ArgumentNullException(nameof(factory));
        }

        builder.Services.AddIdSerializer(factory);
        return builder;
    }
}
