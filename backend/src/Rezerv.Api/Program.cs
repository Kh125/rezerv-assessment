using Microsoft.EntityFrameworkCore;
using Rezerv.Application;
using Rezerv.Infrastructure;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(o =>
{
    o.SwaggerDoc("v1", new() { Title = "Rezerv Checkout API", Version = "v1" });
    var xml = Path.Combine(AppContext.BaseDirectory, "Rezerv.Api.xml");
    if (File.Exists(xml)) o.IncludeXmlComments(xml);
});
builder.Services.AddProblemDetails();
var twoC2P = builder.Configuration.GetSection("TwoC2P").Get<TwoC2POptions>() ?? new TwoC2POptions();
builder.Services.AddSingleton(twoC2P);
var checkoutOptions = builder.Configuration.GetSection("Checkout").Get<CheckoutOptions>() ?? new CheckoutOptions();
builder.Services.AddSingleton(checkoutOptions);

var allowedOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "http://localhost:3000",
    "http://127.0.0.1:3000",
    checkoutOptions.FrontendBaseUrl.TrimEnd('/'),
};
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p
    .WithOrigins([.. allowedOrigins])
    .AllowAnyHeader().AllowAnyMethod()));

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? "Server=localhost;Port=3306;Database=rezerv;User=rezerv;Password=rezerv";
builder.Services.AddDbContext<AppDbContext>(o =>
    o.UseMySql(connectionString, new MySqlServerVersion(new Version(8, 0, 0))));
builder.Services.AddScoped<IAppDbContext>(sp => sp.GetRequiredService<AppDbContext>());

var redisConnection = builder.Configuration["Redis:Connection"] ?? "localhost:6379";
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    ConnectionMultiplexer.Connect(redisConnection));
builder.Services.AddSingleton<IDistributedLock, RedisDistributedLock>();
builder.Services.AddSingleton<ICache, RedisCache>();

if (string.IsNullOrWhiteSpace(twoC2P.MerchantId) || string.IsNullOrWhiteSpace(twoC2P.SecretKey))
    throw new InvalidOperationException(
        "TwoC2P:MerchantId and TwoC2P:SecretKey are required (set via environment variables or appsettings.Development.json).");
builder.Services.AddHttpClient<IPaymentProvider, TwoC2PProvider>(c => c.Timeout = TimeSpan.FromSeconds(30));

builder.Services.AddScoped<CatalogService>();
builder.Services.AddScoped<CheckoutService>();

var app = builder.Build();

app.UseCors();
app.Use(async (context, next) =>
{
    try { await next(); }
    catch (Exception ex) when (ex is NotFoundException or ValidationException or ConflictException)
    {
        var status = ex switch
        {
            NotFoundException => StatusCodes.Status404NotFound,
            ConflictException => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new
        {
            type = $"https://httpstatuses.io/{status}",
            title = ex.Message,
            status,
        });
    }
});

app.UseSwagger();
app.UseSwaggerUI(); // /swagger
app.MapControllers();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    for (var i = 0; ; i++)
    {
        try { db.Database.Migrate(); break; }
        catch when (i < 30) { Thread.Sleep(2000); } // wait for MySQL in docker compose
    }
}

app.Run();
