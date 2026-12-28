using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc;
using Rezerv.Application;

namespace Rezerv.Api.Controllers;

[ApiController]
[Route("api")]
[Produces("application/json")]
public class CheckoutController(CatalogService catalog, CheckoutService checkout) : ControllerBase
{
    /// <summary>List seeded customers (Redis cache-aside, 5 minute TTL).</summary>
    [HttpGet("customers")]
    [ProducesResponseType(typeof(List<CustomerDto>), StatusCodes.Status200OK)]
    public Task<List<CustomerDto>> Customers(CancellationToken ct) => catalog.CustomersAsync(ct);

    /// <summary>List seeded products (Redis cache-aside, 5 minute TTL). Checkout always re-reads the price.</summary>
    [HttpGet("products")]
    [ProducesResponseType(typeof(List<ProductDto>), StatusCodes.Status200OK)]
    public Task<List<ProductDto>> Products(CancellationToken ct) => catalog.ProductsAsync(ct);

    /// <summary>Saved cards for a customer (masked numbers only).</summary>
    [HttpGet("customers/{id:int}/cards")]
    [ProducesResponseType(typeof(List<CardDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<List<CardDto>> Cards(int id, CancellationToken ct) => catalog.CardsAsync(id, ct);

    /// <summary>
    /// Start a checkout. Requires an Idempotency-Key header (a UUID generated when
    /// the checkout page loads). Same key + same body replays the original response;
    /// same key + different body returns 409; concurrent duplicates create exactly
    /// one transaction and one provider call.
    /// Example body: {"customerId":1,"productId":1,"customerCardId":null}
    /// Example response: {"invoiceNo":"INV20261224000123","status":"Pending","redirectUrl":"https://sandbox-pgw-ui.2c2p.com/payment/4.3/#/token/..."}
    /// </summary>
    [HttpPost("checkout")]
    [ProducesResponseType(typeof(CheckoutResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public Task<CheckoutResponse> Checkout(
        [FromBody] CheckoutRequest request,
        [FromHeader(Name = "Idempotency-Key"), Required] string? idempotencyKey,
        CancellationToken ct) => checkout.CheckoutAsync(request, idempotencyKey, ct);

    /// <summary>Transaction status for the result page. Never cached.</summary>
    [HttpGet("transactions/{invoiceNo}")]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<TransactionDto> Transaction(string invoiceNo, CancellationToken ct) =>
        checkout.GetTransactionAsync(invoiceNo, ct);

    /// <summary>
    /// Confirm a still-Pending transaction via Payment Inquiry. The result page
    /// calls this after a 3DS return; it is also a fallback if a notification is late.
    /// </summary>
    [HttpPost("transactions/{invoiceNo}/refresh-inquiry")]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public Task<TransactionDto> RefreshInquiry(string invoiceNo, CancellationToken ct) =>
        checkout.RefreshInquiryAsync(invoiceNo, ct);

    /// <summary>
    /// Browser return from the 2C2P hosted page (frontendReturnUrl). 2C2P POSTs
    /// here; we ignore every return parameter and 302 to the result page,
    /// which polls our database for the real status.
    /// </summary>
    [HttpGet("payments/return")]
    [HttpPost("payments/return")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    public IActionResult PaymentReturn(
        [FromQuery] string invoiceNo,
        [FromServices] CheckoutOptions options) =>
        Redirect($"{options.FrontendBaseUrl.TrimEnd('/')}/result?invoiceNo={Uri.EscapeDataString(invoiceNo)}");

    public record NotificationRequest(string Payload);

    /// <summary>
    /// 2C2P backend notification (backendReturnUrl). Body: {"payload":"&lt;HS256 JWT&gt;"}.
    /// Signature and amount are verified; duplicate notifications are safe.
    /// </summary>
    [HttpPost("payments/2c2p/notification")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Notification([FromBody] NotificationRequest request, CancellationToken ct)
    {
        await checkout.HandleNotificationAsync(request.Payload, ct);
        return Ok(new { received = true });
    }
}
