namespace BiUM.BiMapper.Benchmarks;

public enum Status
{
    Draft = 0,
    Active = 1,
    Closed = 2
}

public class Customer
{
    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;
}

public class OrderLine
{
    public Guid Id { get; set; }

    public string Product { get; set; } = string.Empty;

    public int Quantity { get; set; }

    public decimal Price { get; set; }
}

public class Order
{
    public Guid Id { get; set; }

    public string Number { get; set; } = string.Empty;

    public DateOnly Date { get; set; }

    public TimeOnly Time { get; set; }

    public decimal Total { get; set; }

    public int? Priority { get; set; }

    public bool Active { get; set; }

    public Status Status { get; set; }

    public string? Note { get; set; }

    public Guid CustomerId { get; set; }

    public Customer Customer { get; set; } = new();

    public List<OrderLine> Lines { get; set; } = [];
}

public class OrderLineDto
{
    public Guid Id { get; set; }

    public string? Product { get; set; }

    public int Quantity { get; set; }

    public decimal Price { get; set; }
}

public class OrderFlatDto
{
    public Guid Id { get; set; }

    public string? Number { get; set; }

    public DateOnly Date { get; set; }

    public TimeOnly Time { get; set; }

    public decimal Total { get; set; }

    public int? Priority { get; set; }

    public bool Active { get; set; }

    public Status Status { get; set; }

    public string? Note { get; set; }

    public Guid CustomerId { get; set; }
}

public class OrderDto
{
    public Guid Id { get; set; }

    public string? Number { get; set; }

    public DateOnly Date { get; set; }

    public decimal Total { get; set; }

    public int? Priority { get; set; }

    public Status Status { get; set; }

    public string? CustomerName { get; set; }

    public string? CustomerEmail { get; set; }

    public string? Title { get; set; }

    public List<OrderLineDto> Lines { get; set; } = [];
}

public static class TestData
{
    public static Order CreateOrder(int lineCount)
    {
        return new Order
        {
            Id = Guid.NewGuid(),
            Number = "ORD-1001",
            Date = new DateOnly(2026, 12, 7),
            Time = new TimeOnly(10, 30),
            Total = 1250.75m,
            Priority = 3,
            Active = true,
            Status = Status.Active,
            Note = "note",
            CustomerId = Guid.NewGuid(),
            Customer = new Customer { Id = Guid.NewGuid(), Name = "Acme", Email = "info@acme.test" },
            Lines = [.. Enumerable.Range(0, lineCount).Select(i => new OrderLine { Id = Guid.NewGuid(), Product = "P" + i, Quantity = i, Price = i * 1.5m })]
        };
    }
}