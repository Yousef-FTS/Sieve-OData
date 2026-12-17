using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.OData;
using Microsoft.AspNetCore.OData.Query;
using Microsoft.AspNetCore.OData.Routing.Controllers;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OData.ModelBuilder;

using Npgsql;

using Sieve.Models;
using Sieve.Services;

using Testcontainers.PostgreSql;

using Xunit;
using Xunit.Abstractions;

// Q1-Q4 from the Sieve vs OData spike. The fixture uses only synthetic product data.
public sealed class SieveODataBenchmarks(ITestOutputHelper output)
{
    [Theory]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Q1_ExactBarcodeMatchesAcrossApproaches(int productCount)
    {
        const string barcode = "000000000042";
        await using var postgres = new PostgreSqlBuilder("postgres:16").Build();
        await postgres.StartAsync();
        var commands = new ConcurrentQueue<string>();
        await using var app = CreateApp(postgres.GetConnectionString(), commands);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BenchmarkDbContext>();
        await db.Database.EnsureCreatedAsync();
        for (var start = 1; start <= productCount; start += 1_000)
        {
            db.Products.AddRange(Enumerable.Range(start, 1_000).Select(id => new Product(id, $"Product {id}", id % 50)
            {
                Barcode = (id == 43 ? 42 : id).ToString("D12", CultureInfo.InvariantCulture),
                IsDeleted = id == 43,
                Status = id == 44 ? ProductStatus.Inactive : ProductStatus.Active
            }));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }

        await app.StartAsync();
        using var client = app.GetTestClient();

        commands.Clear();
        using var response = await client.GetAsync("/odata/Products?$filter=Barcode%20eq%20%27000000000042%27");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        var odataProduct = Assert.Single(json.RootElement.GetProperty("value").EnumerateArray());
        Assert.Equal(42, odataProduct.GetProperty("Id").GetInt32());
        var odataSql = AssertBarcodeSql("OData", commands);

        commands.Clear();
        var sieveProducts = await new BenchmarkSieveProcessor().Apply(new SieveModel { Filters = $"Barcode=={barcode}" },
            db.ActiveProducts(), applySorting: false, applyPagination: false).ToListAsync();
        Assert.Equal(42, Assert.Single(sieveProducts).Id);
        var sieveSql = AssertBarcodeSql("Sieve", commands);

        commands.Clear();
        var typedProducts = await db.ActiveProducts().Where(product => product.Barcode == barcode).ToListAsync();
        Assert.Equal(42, Assert.Single(typedProducts).Id);
        var typedSql = AssertBarcodeSql("Typed EF Core", commands);

        await ExplainAsync("Q1", productCount, postgres.GetConnectionString(),
            [("OData", odataSql), ("Sieve", sieveSql), ("Typed EF Core", typedSql)]);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Q2_CaseInsensitiveContainsMatchesAcrossApproaches(int productCount)
    {
        await using var postgres = new PostgreSqlBuilder("postgres:16").Build();
        await postgres.StartAsync();
        var commands = new ConcurrentQueue<string>();
        await using var app = CreateApp(postgres.GetConnectionString(), commands);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BenchmarkDbContext>();
        await db.Database.EnsureCreatedAsync();
        await SeedCatalogueAsync(db, productCount);

        await app.StartAsync();
        using var client = app.GetTestClient();
        var expected = Enumerable.Range(1, productCount).Where(id => id <= 5 || id % 100 == 0).ToArray();

        commands.Clear();
        using var response = await client.GetAsync("/odata/Products?$filter=contains(tolower(Name),%27aspirin%27)");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(expected, json.RootElement.GetProperty("value").EnumerateArray()
            .Select(product => product.GetProperty("Id").GetInt32()).Order().ToArray());
        var odataSql = CaptureNameSql("OData", commands);

        commands.Clear();
        var sieveProducts = await new BenchmarkSieveProcessor().Apply(new SieveModel { Filters = "Name@=*aspirin" },
            db.ActiveProducts(), applySorting: false, applyPagination: false).ToListAsync();
        Assert.Equal(expected, sieveProducts.Select(product => product.Id).Order().ToArray());
        var sieveSql = CaptureNameSql("Sieve", commands);

        commands.Clear();
        var typedProducts = await db.ActiveProducts().Where(product => EF.Functions.ILike(product.Name, "%aspirin%")).ToListAsync();
        Assert.Equal(expected, typedProducts.Select(product => product.Id).Order().ToArray());
        var typedSql = CaptureNameSql("Typed EF Core", commands);

        await ExplainAsync("Q2", productCount, postgres.GetConnectionString(),
            [("OData", odataSql), ("Sieve", sieveSql), ("Typed EF Core", typedSql)]);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Q3_CategoryAndComputedStockStatusMatchAcrossApproaches(int productCount)
    {
        const int categoryId = 42;
        await using var postgres = new PostgreSqlBuilder("postgres:16").Build();
        await postgres.StartAsync();
        var commands = new ConcurrentQueue<string>();
        await using var app = CreateApp(postgres.GetConnectionString(), commands);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BenchmarkDbContext>();
        await db.Database.EnsureCreatedAsync();
        await SeedCatalogueAsync(db, productCount);

        var expected = Enumerable.Range(1, productCount)
            .Where(id => id % 100 == categoryId && id / 100 % 5 is 1 or 2).ToArray();

        await app.StartAsync();
        using var client = app.GetTestClient();
        commands.Clear();
        using var response = await client.GetAsync(
            "/odata/StockProducts?$filter=CategoryId%20eq%2042%20and%20StockStatus%20eq%20Benchmark.StockStatus%27LowStock%27");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(expected, json.RootElement.GetProperty("value").EnumerateArray()
            .Select(product => product.GetProperty("Id").GetInt32()).Order().ToArray());
        var odataSql = CaptureStockSql("OData", commands);

        commands.Clear();
        var sieveProducts = await new BenchmarkSieveProcessor().Apply(
            new SieveModel { Filters = $"CategoryId=={categoryId},StockStatus=={(int)StockStatus.LowStock}" },
            db.StockProducts(), applySorting: false, applyPagination: false).ToListAsync();
        Assert.Equal(expected, sieveProducts.Select(product => product.Id).Order().ToArray());
        var sieveSql = CaptureStockSql("Sieve", commands);

        commands.Clear();
        var typedProducts = await db.StockProducts().Where(product =>
            product.CategoryId == categoryId && product.StockStatus == StockStatus.LowStock).ToListAsync();
        Assert.Equal(expected, typedProducts.Select(product => product.Id).Order().ToArray());
        var typedSql = CaptureStockSql("Typed EF Core", commands);

        await ExplainAsync("Q3", productCount, postgres.GetConnectionString(),
            [("OData", odataSql), ("Sieve", sieveSql), ("Typed EF Core", typedSql)]);
    }

    [Theory]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public async Task Q4_CategorySortPageAndCountMatchAcrossApproaches(int productCount)
    {
        const int pageSize = 25;
        await using var postgres = new PostgreSqlBuilder("postgres:16").Build();
        await postgres.StartAsync();
        var commands = new ConcurrentQueue<string>();
        await using var app = CreateApp(postgres.GetConnectionString(), commands);
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<BenchmarkDbContext>();
        await db.Database.EnsureCreatedAsync();
        db.Categories.AddRange(Enumerable.Range(0, 100).Select(id => new Category
        {
            Id = id,
            Name = $"Category {99 - id:D2}"
        }));
        await db.SaveChangesAsync();
        await SeedCatalogueAsync(db, productCount, useRepeatedNames: true);

        var expected = Enumerable.Range(1, productCount).Where(id => id is not (43 or 44))
            .OrderByDescending(id => id % 100).ThenBy(id => id / 100 % 3).ThenBy(id => id)
            .Skip(pageSize).Take(pageSize).ToArray();

        await app.StartAsync();
        using var client = app.GetTestClient();
        commands.Clear();
        using var response = await client.GetAsync(
            "/odata/CatalogueProducts?$orderby=CategoryName,Name,Id&$skip=25&$top=25&$count=true");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(productCount - 2, json.RootElement.GetProperty("@odata.count").GetInt32());
        Assert.Equal(expected, json.RootElement.GetProperty("value").EnumerateArray()
            .Select(product => product.GetProperty("Id").GetInt32()).ToArray());
        var odataSql = CapturePageAndCount("OData", commands);

        commands.Clear();
        var query = db.CatalogueProducts();
        Assert.Equal(productCount - 2, await query.CountAsync());
        var sievePage = await new BenchmarkSieveProcessor().Apply(
            new SieveModel { Sorts = "CategoryName,Name,Id", Page = 2, PageSize = pageSize },
            query).ToListAsync();
        Assert.Equal(expected, sievePage.Select(product => product.Id).ToArray());
        var sieveSql = CapturePageAndCount("Sieve", commands);

        commands.Clear();
        Assert.Equal(productCount - 2, await query.CountAsync());
        var typedPage = await query.OrderBy(product => product.CategoryName)
            .ThenBy(product => product.Name).ThenBy(product => product.Id)
            .Skip(pageSize).Take(pageSize).ToListAsync();
        Assert.Equal(expected, typedPage.Select(product => product.Id).ToArray());
        var typedSql = CapturePageAndCount("Typed EF Core", commands);

        await ExplainAsync("Q4-page", productCount, postgres.GetConnectionString(),
            [("OData", odataSql.Page), ("Sieve", sieveSql.Page), ("Typed EF Core", typedSql.Page)]);
        await ExplainAsync("Q4-count", productCount, postgres.GetConnectionString(),
            [("OData", odataSql.Count), ("Sieve", sieveSql.Count), ("Typed EF Core", typedSql.Count)]);
    }

    private (string Page, string Count) CapturePageAndCount(string approach, ConcurrentQueue<string> commands)
    {
        Assert.Equal(2, commands.Count);
        var count = Assert.Single(commands, command => command.Contains("SELECT count(*)", StringComparison.OrdinalIgnoreCase));
        var page = Assert.Single(commands, command => command.Contains("ORDER BY", StringComparison.Ordinal));
        Assert.Contains("JOIN", page);
        Assert.Contains("LIMIT", page);
        Assert.Contains("OFFSET", page);
        Assert.DoesNotContain("LIMIT", count);
        output.WriteLine($"{approach} count{Environment.NewLine}{count}");
        output.WriteLine($"{approach} page{Environment.NewLine}{page}");
        return (page, count);
    }

    private string CaptureStockSql(string approach, ConcurrentQueue<string> commands)
    {
        var sql = Assert.Single(commands);
        output.WriteLine($"{approach}{Environment.NewLine}{sql}");
        Assert.Matches(@"(?s)WHERE .*category_id.*CASE.*low_stock_threshold.*END", sql);
        return sql;
    }

    private static async Task SeedCatalogueAsync(BenchmarkDbContext db, int productCount, bool useRepeatedNames = false)
    {
        string[] names = ["Aspirin", "ASPIRIN", "aspirin", "Aspirin 500mg", "Children's Aspirin"];
        for (var start = 1; start <= productCount; start += 1_000)
        {
            db.Products.AddRange(Enumerable.Range(start, 1_000).Select(id =>
                new Product(id, useRepeatedNames ? $"Product {id / 100 % 3}" : id <= names.Length ? names[id - 1]
                    : id is 43 or 44 || id % 100 == 0 ? "Generic ASPIRIN" : $"Product {id}", id / 100 % 5)
                {
                    CategoryId = id % 100,
                    LowStockThreshold = 2,
                    Barcode = id.ToString("D12", CultureInfo.InvariantCulture),
                    IsDeleted = id == 43,
                    Status = id == 44 ? ProductStatus.Inactive : ProductStatus.Active
                }));
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
        }
    }

    private string CaptureNameSql(string approach, ConcurrentQueue<string> commands)
    {
        var sql = Assert.Single(commands);
        output.WriteLine($"{approach}{Environment.NewLine}{sql}");
        Assert.Matches(@"WHERE .*p\.status = 'Active' AND NOT \(p\.is_deleted\) AND .*p\.""Name""", sql);
        return sql;
    }

    private async Task ExplainAsync(string queryId, int productCount, string connectionString,
        (string Approach, string CommandLog)[] queries)
    {
        // This connection points only to the disposable PostgreSQL test container.
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using (var analyze = new NpgsqlCommand(queryId.StartsWith("Q4", StringComparison.Ordinal) ? "ANALYZE \"Products\", \"Categories\"" : "ANALYZE \"Products\"", connection))
            await analyze.ExecuteNonQueryAsync();

        // Round -1 warms up each query. Rotate the order in every subsequent round.
        const int repetitions = 5;
        for (var round = -1; round < repetitions; round++)
        {
            for (var offset = 0; offset < queries.Length; offset++)
            {
                var (approach, commandLog) = queries[(round + 1 + offset) % queries.Length];
                await using var explain = new NpgsqlCommand("EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + commandLog[commandLog.IndexOf("SELECT ", StringComparison.Ordinal)..], connection);
                var parameters = commandLog.Split("], CommandType", 2)[0];
                foreach (Match parameter in Regex.Matches(parameters, @"@(\w+)='([^']*)'"))
                {
                    object value = queryId is "Q3" or "Q4-page" or "Q4-count"
                        ? int.Parse(parameter.Groups[2].Value, CultureInfo.InvariantCulture)
                        : parameter.Groups[2].Value;
                    explain.Parameters.AddWithValue(parameter.Groups[1].Value, value);
                }
                using var result = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync())!);
                var report = result.RootElement[0];
                var plan = report.GetProperty("Plan");
                if (round >= 0)
                {
                    var index = FindIndex(plan) ?? "none";
                    output.WriteLine(
                        "{8} {0} | {1} | run {2} | {3} | {4} | hit {5} | read {6} | execution {7:F3} ms",
                        productCount, approach, round + 1, DescribePlan(plan), index,
                        plan.GetProperty("Shared Hit Blocks").GetInt32(), plan.GetProperty("Shared Read Blocks").GetInt32(),
                        report.GetProperty("Execution Time").GetDouble(), queryId);
                }
            }
        }
    }

    private static string DescribePlan(JsonElement plan)
    {
        var node = plan.GetProperty("Node Type").GetString()!;
        return plan.TryGetProperty("Plans", out var children)
            ? $"{node} ({string.Join(", ", children.EnumerateArray().Select(DescribePlan))})"
            : node;
    }

    private static string? FindIndex(JsonElement plan)
    {
        if (plan.TryGetProperty("Index Name", out var index))
            return index.GetString();
        if (plan.TryGetProperty("Plans", out var children))
            return children.EnumerateArray().Select(FindIndex).FirstOrDefault(name => name is not null);
        return null;
    }

    private string AssertBarcodeSql(string approach, ConcurrentQueue<string> commands)
    {
        var sql = Assert.Single(commands);
        output.WriteLine($"{approach}{Environment.NewLine}{sql}");
        Assert.Matches(@"WHERE .*p\.status = 'Active' AND NOT \(p\.is_deleted\) AND (?:p\.barcode IS NOT NULL AND )?p\.barcode = (?:@\w+|'000000000042')", sql);
        return sql;
    }

    private static WebApplication CreateApp(string connectionString, ConcurrentQueue<string> commands)
    {
        var model = new ODataConventionModelBuilder();
        model.EntitySet<Product>("Products");
        model.EntitySet<StockProduct>("StockProducts");
        model.EntitySet<CatalogueProduct>("CatalogueProducts");
        model.EnumType<StockStatus>().Namespace = "Benchmark";
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(ProductsController).Assembly.GetName().Name
        });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddDbContext<BenchmarkDbContext>(options =>
            // Capture the SQL and parameter values for replay against the disposable database.
            options.UseNpgsql(connectionString).EnableSensitiveDataLogging()
                .LogTo(commands.Enqueue, [RelationalEventId.CommandExecuted]));
        builder.Services.AddControllers().AddOData(options =>
            options.Filter().OrderBy().Count().SetMaxTop(100)
                .AddRouteComponents("odata", model.GetEdmModel()));

        var app = builder.Build();
        app.MapControllers();
        return app;
    }
}

public sealed class ProductsController(BenchmarkDbContext db) : ODataController
{
    [EnableQuery]
    public IQueryable<Product> Get() => db.ActiveProducts();
}

public sealed class StockProductsController(BenchmarkDbContext db) : ODataController
{
    [EnableQuery]
    public IQueryable<StockProduct> Get() => db.StockProducts();
}

public sealed class CatalogueProductsController(BenchmarkDbContext db) : ODataController
{
    [EnableQuery]
    public IQueryable<CatalogueProduct> Get() => db.CatalogueProducts();
}

public sealed class CatalogueProduct
{
    public int Id { get; init; }
    public required string Name { get; init; }
    public required string CategoryName { get; init; }
}

public sealed class Category
{
    public int Id { get; init; }
    public required string Name { get; init; }
}

public sealed class BenchmarkDbContext(DbContextOptions<BenchmarkDbContext> options) : DbContext(options)
{
    public DbSet<Product> Products => Set<Product>();
    public DbSet<Category> Categories => Set<Category>();

    public IQueryable<CatalogueProduct> CatalogueProducts() =>
        ActiveProducts().Join(Categories, product => product.CategoryId, category => category.Id,
            (product, category) => new CatalogueProduct
            {
                Id = product.Id,
                Name = product.Name,
                CategoryName = category.Name
            });

    public IQueryable<Product> ActiveProducts() =>
        Products.AsNoTracking().Where(product => product.Status == ProductStatus.Active && !product.IsDeleted);

    public IQueryable<StockProduct> StockProducts() =>
        ActiveProducts().Select(product => new StockProduct
        {
            Id = product.Id,
            CategoryId = product.CategoryId,
            StockStatus = product.AvailableStock <= 0 ? StockStatus.OutOfStock
                : product.AvailableStock <= product.LowStockThreshold ? StockStatus.LowStock
                : StockStatus.InStock
        });

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Category>().Property(category => category.Id).ValueGeneratedNever();
        var product = modelBuilder.Entity<Product>();
        product.Property(item => item.CategoryId).HasColumnName("category_id");
        product.Property(item => item.LowStockThreshold).HasColumnName("low_stock_threshold");
        product.HasIndex(item => item.CategoryId).HasDatabaseName("ix_products_category_id");
        product.Property(item => item.Barcode).HasColumnName("barcode");
        product.Property(item => item.Status).HasColumnName("status").HasConversion<string>();
        product.Property(item => item.IsDeleted).HasColumnName("is_deleted");
        product.HasIndex(item => item.Barcode).IsUnique()
            .HasFilter("NOT is_deleted").HasDatabaseName("ux_products_barcode");
    }
}

internal sealed class BenchmarkSieveProcessor()
    : SieveProcessor(Microsoft.Extensions.Options.Options.Create(new SieveOptions { ThrowExceptions = true }))
{
    protected override SievePropertyMapper MapProperties(SievePropertyMapper mapper)
    {
        mapper.Property<Product>(product => product.Barcode).CanFilter();
        mapper.Property<Product>(product => product.Name).CanFilter();
        mapper.Property<StockProduct>(product => product.CategoryId).CanFilter();
        mapper.Property<StockProduct>(product => product.StockStatus).CanFilter();
        mapper.Property<CatalogueProduct>(product => product.Id).CanSort();
        mapper.Property<CatalogueProduct>(product => product.Name).CanSort();
        mapper.Property<CatalogueProduct>(product => product.CategoryName).CanSort();
        return mapper;
    }
}

public enum StockStatus { InStock, LowStock, OutOfStock }
public sealed class StockProduct
{
    public int Id { get; init; }
    public int CategoryId { get; init; }
    public StockStatus StockStatus { get; init; }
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
