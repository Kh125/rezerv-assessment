namespace Rezerv.Domain;

public enum PaymentType { OneTime, Recurring }
public enum TransactionStatus { Pending, Succeeded, Failed }

public class Customer
{
    public int Id { get; set; }
    public string FirstName { get; set; } = "";
    public string LastName { get; set; } = "";
    public string Email { get; set; } = "";
    public string FullName => $"{FirstName} {LastName}";
}

public class Product
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public decimal Price { get; set; }
    public string Currency { get; set; } = "SGD";
    public PaymentType PaymentType { get; set; }
}

public class PaymentTransaction
{
    public long Id { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public int ProductId { get; set; }
    public Product? Product { get; set; }
    public string InvoiceNo { get; set; } = "";
    public string IdempotencyKey { get; set; } = "";
    public string RequestHash { get; set; } = "";
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "SGD";
    public TransactionStatus Status { get; set; } = TransactionStatus.Pending;
    public string? PaymentChannel { get; set; }
    public string? MaskedCardNo { get; set; }
    public string? ProviderRef { get; set; }
    public string? RespCode { get; set; }
    public string? RespDesc { get; set; }
    public string? PaymentToken { get; set; }
    public string? RedirectUrl { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? PaidAt { get; set; }
}

public class CustomerCard
{
    public int Id { get; set; }
    public int CustomerId { get; set; }
    public Customer? Customer { get; set; }
    public string CustomerToken { get; set; } = "";
    public string MaskedCardNo { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
