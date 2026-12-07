using BiUM.BiMapper;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace Microsoft.Extensions.DependencyInjection;

public static class BiMapperServiceCollectionExtensions
{
    private static readonly Type[] ServiceInterfaces =
    [
        typeof(IValueResolver<,,>),
        typeof(IMemberValueResolver<,,,>),
        typeof(ITypeConverter<,>),
        typeof(IValueConverter<,>)
    ];

    public static IServiceCollection AddBiMapper(this IServiceCollection services, params Assembly[] assemblies)
    {
        return services.AddBiMapper(null, assemblies);
    }

    public static IServiceCollection AddBiMapper(this IServiceCollection services, Action<MapperConfigurationOptions>? configure, params Assembly[] assemblies)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(assemblies);

        var types = assemblies.Distinct().SelectMany(SafeGetTypes).Where(t => t is { IsAbstract: false, IsInterface: false, IsGenericTypeDefinition: false }).ToList();

        var profiles = types
            .Where(t => typeof(Profile).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .Select(t => (Profile)Activator.CreateInstance(t)!)
            .ToList();

        services.AddSingleton(_ => new MapperConfiguration(options =>
        {
            options.AddProfiles(profiles);
            configure?.Invoke(options);
        }));

        services.AddSingleton<IMapper>(serviceProvider =>
        {
            var configuration = serviceProvider.GetRequiredService<MapperConfiguration>();

            return configuration.CreateMapper(type => ActivatorUtilities.GetServiceOrCreateInstance(serviceProvider, type));
        });

        foreach (var type in types)
        {
            if (type.GetInterfaces().Any(i => i.IsGenericType && ServiceInterfaces.Contains(i.GetGenericTypeDefinition())))
            {
                services.AddTransient(type);
            }
        }

        return services;
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.Where(t => t is not null).Select(t => t!);
        }
    }
}