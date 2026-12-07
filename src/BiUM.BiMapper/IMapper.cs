using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Linq.Expressions;

namespace BiUM.BiMapper;

public interface IMapper
{
    TDestination Map<TDestination>(object? source);

    TDestination Map<TDestination>(object? source, Action<IMappingOperationOptions> options);

    TDestination Map<TSource, TDestination>(TSource source);

    TDestination Map<TSource, TDestination>(TSource source, TDestination destination);

    TDestination Map<TSource, TDestination>(TSource source, TDestination destination, Action<IMappingOperationOptions> options);

    object? Map(object? source, Type sourceType, Type destinationType);

    IQueryable<TDestination> ProjectTo<TDestination>(IQueryable source, object? parameters = null);

    IQueryable<TDestination> ProjectTo<TDestination>(IQueryable source, object? parameters, params Expression<Func<TDestination, object?>>[] membersToExpand);

    Expression<Func<TSource, TDestination>> GetProjection<TSource, TDestination>(object? parameters = null);

    Expression<Func<TSource, TResult>> MapExpression<TSource, TDestination, TResult>(Expression<Func<TDestination, TResult>> expression);

    IEnumerable<TDestination> MapDataReader<TDestination>(IDataReader reader);

    IReadOnlyList<MapperWarmupFailure> Warmup(bool includeProjections = true);
}