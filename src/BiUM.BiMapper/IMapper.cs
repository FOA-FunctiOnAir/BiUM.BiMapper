using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;

namespace BiUM.BiMapper;

public interface IMapper
{
    TDestination Map<TDestination>(object? source);

    TDestination Map<TSource, TDestination>(TSource source);

    TDestination Map<TSource, TDestination>(TSource source, TDestination destination);

    object? Map(object? source, Type sourceType, Type destinationType);

    IQueryable<TDestination> ProjectTo<TDestination>(IQueryable source, object? parameters = null);

    Expression<Func<TSource, TDestination>> GetProjection<TSource, TDestination>(object? parameters = null);

    IReadOnlyList<MapperWarmupFailure> Warmup(bool includeProjections = true);
}
