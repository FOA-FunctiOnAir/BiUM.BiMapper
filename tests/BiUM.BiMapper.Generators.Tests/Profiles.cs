using System.Reflection;

namespace BiUM.BiMapper.Generators.Tests;

public sealed class OrderProfile : Profile
{
    public OrderProfile()
    {
        CreateMap<Order, OrderDto>()
            .ForMember(d => d.Display, o => o.MapFrom(s => s.Customer!.Name + "/" + s.Customer.Address!.City))
            .ForMember(d => d.CityUpper, o => o.MapFrom(s => s.Customer!.Address!.City.ToUpperInvariant()))
            .ForMember(d => d.LineCount, o => o.MapFrom(s => s.Lines.Count(l => l.Quantity > 1)))
            .ForMember(d => d.Total, o => o.MapFrom(s => s.Lines.Sum(l => l.Price * l.Quantity)))
            .ForMember(d => d.Formatted, o => o.MapFrom(s => TestFormatting.Format(s.Number, s.Id)))
            .ForMember(d => d.Secret, o => o.Ignore())
            .ForMember(d => d.Number, o => o.ExplicitExpansion())
            .ForPath(d => d.PathValue, o => o.MapFrom(s => s.Number + "!"))
            .Ignore(d => d.Unused);

        CreateMap<OrderLine, OrderLineDto>();
        CreateMap<Customer, CustomerDto>();
        CreateMap<Address, AddressDto>();

        CreateMap<Order, OrderSummary>()
            .ForMember(d => d.Total, o => o.MapFrom(s => s.Lines.Sum(l => l.Price * l.Quantity)));

        CreateMap<Order, OrderRecord>();
        CreateMap<Account, AccountDto>();
        CreateMap<Account, RequiredAccountDto>();
    }
}

public sealed class UnsupportedProfile : Profile
{
    public UnsupportedProfile()
    {
        CreateMap<Node, NodeDto>();

        CreateMap<Gadget, GadgetDto>()
            .ForMember(d => d.Name, o => o.Condition(s => s.Id > 0));

        CreateMap<Gadget, GadgetView>()
            .AfterMap((s, d) => d.Name = s.Name + "?");
    }
}

public sealed class MapFromProfile : Profile
{
    public MapFromProfile(Assembly assembly)
    {
        foreach (var type in assembly.GetExportedTypes())
        {
            if (type.IsAbstract || type.IsInterface)
            {
                continue;
            }

            foreach (var @interface in type.GetInterfaces().Where(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IMapFrom<>)))
            {
                var instance = Activator.CreateInstance(type);

                @interface.GetMethod(nameof(IMapFrom<object>.Mapping))!.Invoke(instance, [this]);
            }
        }
    }
}