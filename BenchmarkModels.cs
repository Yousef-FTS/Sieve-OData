public sealed class Category
{
    public int Id { get; init; }
    public required string Name { get; init; }
}

public sealed class CatalogueProduct
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string CategoryName { get; init; }
}

public enum ProductStatus { Active, Inactive }

public sealed record Product(int Id, string Name, int AvailableStock)
{
    public int CategoryId { get; init; }
    public int LowStockThreshold { get; init; }
    public string? Barcode { get; init; }
    public ProductStatus Status { get; init; } = ProductStatus.Active;
    public bool IsDeleted { get; init; }
}

public enum StockStatus { InStock, LowStock, OutOfStock }

public sealed class StockProduct
{
    public int Id { get; init; }
    public int CategoryId { get; init; }
    public StockStatus StockStatus { get; init; }
}
