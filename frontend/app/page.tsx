"use client";
import { Suspense, useEffect, useMemo, useRef, useState } from "react";
import { useRouter, useSearchParams } from "next/navigation";
import { API, getJson, type Card, type Customer, type Product } from "./api";

function Checkout() {
  const router = useRouter();
  const params = useSearchParams();
  const [customers, setCustomers] = useState<Customer[]>([]);
  const [products, setProducts] = useState<Product[]>([]);
  const [cards, setCards] = useState<Card[]>([]);
  const [customerId, setCustomerId] = useState<number>(Number(params.get("customerId")) || 0);
  const [productId, setProductId] = useState<number>(Number(params.get("productId")) || 0);
  const [cardChoice, setCardChoice] = useState<string>("new"); // "new" or a card id
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const idempotencyKey = useRef(crypto.randomUUID());

  useEffect(() => {
    getJson<Customer[]>("/api/customers").then((rows) => {
      setCustomers(rows);
      setCustomerId((v) => v || rows[0]?.id || 0);
    }).catch((e) => setError(e.message));
    getJson<Product[]>("/api/products").then((rows) => {
      setProducts(rows);
      setProductId((v) => v || rows[0]?.id || 0);
    }).catch((e) => setError(e.message));
  }, []);

  useEffect(() => {
    if (!customerId) return;
    setCardChoice("new");
    getJson<Card[]>(`/api/customers/${customerId}/cards`).then(setCards).catch(() => setCards([]));
  }, [customerId]);

  // Reset key when selection changes so retries of a different body don't hit 409.
  useEffect(() => {
    idempotencyKey.current = crypto.randomUUID();
    setError("");
  }, [customerId, productId, cardChoice]);

  const customer = useMemo(() => customers.find((c) => c.id === customerId), [customers, customerId]);
  const product = useMemo(() => products.find((p) => p.id === productId), [products, productId]);

  async function checkout() {
    setBusy(true);
    setError("");
    try {
      const res = await fetch(`${API}/api/checkout`, {
        method: "POST",
        headers: { "Content-Type": "application/json", "Idempotency-Key": idempotencyKey.current },
        body: JSON.stringify({
          customerId, productId,
          customerCardId: cardChoice === "new" ? null : Number(cardChoice),
        }),
      });
      const data = await res.json();
      if (!res.ok) throw new Error(data.title ?? `Checkout failed (${res.status})`);
      if (data.redirectUrl) window.location.href = data.redirectUrl; // hosted page or 3DS
      else router.push(`/result?invoiceNo=${data.invoiceNo}`);
    } catch (e) {
      setError(e instanceof Error ? e.message : "Checkout failed");
      setBusy(false); // same idempotency key is reused if they retry this attempt
    }
  }

  const selectClass = "w-full rounded-lg border border-neutral-300 bg-white px-3 py-2";
  return (
    <div className="space-y-6">
      <header>
        <h1 className="text-2xl font-semibold tracking-tight">Checkout</h1>
        <p className="text-sm text-neutral-500">Singapore · SGD · 2C2P sandbox</p>
      </header>

      <label className="block space-y-1">
        <span className="text-sm font-medium">Customer</span>
        <select className={selectClass} value={customerId} onChange={(e) => setCustomerId(Number(e.target.value))}>
          {customers.map((c) => <option key={c.id} value={c.id}>{c.firstName} {c.lastName} ({c.email})</option>)}
        </select>
      </label>

      <label className="block space-y-1">
        <span className="text-sm font-medium">Product</span>
        <select className={selectClass} value={productId} onChange={(e) => setProductId(Number(e.target.value))}>
          {products.map((p) => (
            <option key={p.id} value={p.id}>{p.name} — {p.currency} {p.price.toFixed(2)} ({p.paymentType})</option>
          ))}
        </select>
      </label>

      <fieldset className="space-y-2">
        <legend className="text-sm font-medium">Payment method</legend>
        <label className="flex items-center gap-2 rounded-lg border border-neutral-300 bg-white px-3 py-2">
          <input type="radio" name="method" checked={cardChoice === "new"} onChange={() => setCardChoice("new")} />
          Pay with a new payment method
        </label>
        {cards.map((card) => (
          <label key={card.id} className="flex items-center gap-2 rounded-lg border border-neutral-300 bg-white px-3 py-2">
            <input type="radio" name="method" checked={cardChoice === String(card.id)}
              onChange={() => setCardChoice(String(card.id))} />
            Saved card {card.maskedCardNo}
          </label>
        ))}
      </fieldset>

      {customer && product && (
        <section className="rounded-lg border border-neutral-200 bg-white p-4 text-sm">
          <h2 className="mb-2 font-medium">Payment summary</h2>
          <dl className="space-y-1 text-neutral-600">
            <div className="flex justify-between"><dt>Customer</dt><dd>{customer.firstName} {customer.lastName}</dd></div>
            <div className="flex justify-between"><dt>Product</dt><dd>{product.name}</dd></div>
            <div className="flex justify-between"><dt>Payment type</dt><dd>{product.paymentType}</dd></div>
            <div className="flex justify-between font-medium text-neutral-900">
              <dt>Total</dt><dd>{product.currency} {product.price.toFixed(2)}</dd>
            </div>
          </dl>
          {product.paymentType === "Recurring" && cardChoice === "new" && (
            <p className="mt-2 text-neutral-500">Card payment only. Tick “save card” on the payment page to save it for renewal.</p>
          )}
        </section>
      )}

      {error && <p className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>}

      <button onClick={checkout} disabled={busy || !customer || !product}
        className="w-full rounded-lg bg-neutral-900 px-4 py-3 font-medium text-white disabled:opacity-40">
        {busy ? "Processing…" : "Checkout"}
      </button>
    </div>
  );
}

export default function Page() {
  return <Suspense><Checkout /></Suspense>;
}
