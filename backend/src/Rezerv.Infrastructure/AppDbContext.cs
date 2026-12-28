using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Rezerv.Application;
using Rezerv.Domain;

namespace Rezerv.Infrastructure;

public class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseMySql(
                "Server=localhost;Port=3306;Database=rezerv;User=rezerv;Password=rezerv",
                new MySqlServerVersion(new Version(8, 0, 0)))
            .Options;
        return new AppDbContext(options);
    }
}

public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options), IAppDbContext
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Product> Products => Set<Product>();
    public DbSet<PaymentTransaction> Transactions => Set<PaymentTransaction>();
    public DbSet<CustomerCard> CustomerCards => Set<CustomerCard>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.Entity<Customer>(e =>
        {
            e.ToTable("customer");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.FirstName).HasColumnName("first_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.LastName).HasColumnName("last_name").HasMaxLength(100).IsRequired();
            e.Property(x => x.Email).HasColumnName("email").HasMaxLength(255).IsRequired();
            e.Ignore(x => x.FullName);
            e.HasData(
                new Customer { Id = 1, FirstName = "Aisha", LastName = "Tan", Email = "aisha@example.com" },
                new Customer { Id = 2, FirstName = "Daniel", LastName = "Lim", Email = "daniel@example.com" },
                new Customer { Id = 3, FirstName = "Mei", LastName = "Chen", Email = "mei@example.com" });
        });

        b.Entity<Product>(e =>
        {
            e.ToTable("product");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.Name).HasColumnName("name").HasMaxLength(150).IsRequired();
            e.Property(x => x.Description).HasColumnName("description").HasMaxLength(500).IsRequired();
            e.Property(x => x.Price).HasColumnName("price").HasColumnType("decimal(12,2)");
            e.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            e.Property(x => x.PaymentType).HasColumnName("payment_type")
                .HasConversion<string>().HasMaxLength(20);
            e.HasData(
                new Product { Id = 1, Name = "Starter Pack", Description = "One-time starter pack", Price = 19.90m, Currency = "SGD", PaymentType = PaymentType.OneTime },
                new Product { Id = 2, Name = "Workshop Seat", Description = "One-time workshop seat", Price = 49.00m, Currency = "SGD", PaymentType = PaymentType.OneTime },
                new Product { Id = 3, Name = "Monthly Membership", Description = "Monthly membership, card saved for renewal", Price = 29.90m, Currency = "SGD", PaymentType = PaymentType.Recurring },
                new Product { Id = 4, Name = "Pro Membership", Description = "Pro monthly membership, card saved for renewal", Price = 79.90m, Currency = "SGD", PaymentType = PaymentType.Recurring });
        });

        b.Entity<PaymentTransaction>(e =>
        {
            e.ToTable("transaction");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.CustomerId).HasColumnName("customer_id");
            e.Property(x => x.ProductId).HasColumnName("product_id");
            e.Property(x => x.InvoiceNo).HasColumnName("invoice_no").HasMaxLength(50).IsRequired();
            e.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").HasMaxLength(100).IsRequired();
            e.Property(x => x.RequestHash).HasColumnName("request_hash").HasMaxLength(64).IsRequired();
            e.Property(x => x.Amount).HasColumnName("amount").HasColumnType("decimal(12,2)");
            e.Property(x => x.Currency).HasColumnName("currency").HasMaxLength(3).IsFixedLength();
            e.Property(x => x.Status).HasColumnName("status").HasConversion<string>().HasMaxLength(20);
            e.Property(x => x.PaymentChannel).HasColumnName("payment_channel").HasMaxLength(20);
            e.Property(x => x.MaskedCardNo).HasColumnName("masked_card_no").HasMaxLength(30);
            e.Property(x => x.ProviderRef).HasColumnName("provider_ref").HasMaxLength(50);
            e.Property(x => x.RespCode).HasColumnName("resp_code").HasMaxLength(10);
            e.Property(x => x.RespDesc).HasColumnName("resp_desc").HasMaxLength(100);
            e.Property(x => x.PaymentToken).HasColumnName("payment_token").HasMaxLength(500);
            e.Property(x => x.RedirectUrl).HasColumnName("redirect_url").HasMaxLength(1000);
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.Property(x => x.PaidAt).HasColumnName("paid_at");
            e.HasIndex(x => x.InvoiceNo).IsUnique();
            e.HasIndex(x => x.IdempotencyKey).IsUnique();
            e.HasIndex(x => x.CustomerId);
            e.HasIndex(x => x.Status);
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
            e.HasOne(x => x.Product).WithMany().HasForeignKey(x => x.ProductId);
        });

        b.Entity<CustomerCard>(e =>
        {
            e.ToTable("customer_card");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).HasColumnName("id");
            e.Property(x => x.CustomerId).HasColumnName("customer_id");
            e.Property(x => x.CustomerToken).HasColumnName("customer_token").HasMaxLength(100).IsRequired();
            e.Property(x => x.MaskedCardNo).HasColumnName("masked_card_no").HasMaxLength(30).IsRequired();
            e.Property(x => x.CreatedAt).HasColumnName("created_at");
            e.HasIndex(x => new { x.CustomerId, x.CustomerToken }).IsUnique();
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        });
    }
}
