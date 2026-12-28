"use client";
import { useEffect, useRef, useState } from "react";
import Link from "next/link";
import { API, getJson, type Transaction } from "../api";

function Result() {
  const [invoiceNo, setInvoiceNo] = useState("");
  useEffect(() => {
    setInvoiceNo(new URLSearchParams(window.location.search).get("invoiceNo") ?? "");
  }, []);
  const [txn, setTxn] = useState<Transaction | null>(null);
  const [error, setError] = useState("");
  const [timedOut, setTimedOut] = useState(false);
  const refreshed = useRef(false);

  useEffect(() => {
    if (!invoiceNo) return;
    let stopped = false;
    let attempts = 0;
    let timer: ReturnType<typeof setTimeout>;

    async function poll() {
      try {
        const data = await getJson<Transaction>(`/api/transactions/${invoiceNo}`);
        if (stopped) return;
        setTxn(data);
        if (data.status === "Pending") {
          attempts += 1;
          if (attempts >= 2 && !refreshed.current) {
            refreshed.current = true;
            await fetch(`${API}/api/transactions/${invoiceNo}/refresh-inquiry`, { method: "POST" })
              .catch(() => undefined);
          }
          if (attempts >= 20) {
            setTimedOut(true);
            return;
          }
          timer = setTimeout(poll, 3000);
        }
      } catch (e) {
        if (!stopped) setError(e instanceof Error ? e.message : "Could not load result");
      }
    }
    poll();
    return () => { stopped = true; clearTimeout(timer); };
  }, [invoiceNo]);

  if (error) return <p className="rounded-lg bg-red-50 px-3 py-2 text-sm text-red-700">{error}</p>;
  if (!txn) return <p className="text-neutral-500">Loading payment result…</p>;

  return (
    <div className="space-y-6">
      <h1 className="text-2xl font-semibold tracking-tight">
        {txn.status === "Succeeded" && "Payment succeeded"}
        {txn.status === "Failed" && "Payment failed"}
        {txn.status === "Pending" && "Processing payment…"}
      </h1>
      <section className="rounded-lg border border-neutral-200 bg-white p-4 text-sm">
        <dl className="space-y-1 text-neutral-600">
          <div className="flex justify-between"><dt>Product</dt><dd>{txn.productName}</dd></div>
          <div className="flex justify-between"><dt>Amount</dt><dd>{txn.currency} {txn.amount.toFixed(2)}</dd></div>
          <div className="flex justify-between"><dt>Invoice</dt><dd>{txn.invoiceNo}</dd></div>
          <div className="flex justify-between"><dt>Status</dt><dd>{txn.status}</dd></div>
          {txn.paymentChannel && <div className="flex justify-between"><dt>Method</dt><dd>{txn.paymentChannel}</dd></div>}
          {txn.maskedCardNo && <div className="flex justify-between"><dt>Card</dt><dd>{txn.maskedCardNo}</dd></div>}
          {txn.status === "Failed" && txn.respDesc && (
            <div className="flex justify-between"><dt>Reason</dt><dd>{txn.respDesc}</dd></div>
          )}
        </dl>
      </section>
      {txn.status === "Pending" && (
        <p className="text-sm text-neutral-500">
          {timedOut
            ? "Still waiting for payment confirmation. Please refresh this page to check again."
            : "Waiting for confirmation. This page checks again every few seconds."}
        </p>
      )}
      {txn.status !== "Pending" && (
        <Link className="inline-block rounded-lg bg-neutral-900 px-4 py-2 font-medium text-white"
          href={`/?customerId=${txn.customerId}&productId=${txn.productId}`}>
          {txn.status === "Failed" ? "Go back and try again" : "Back to checkout"}
        </Link>
      )}
    </div>
  );
}

export default function Page() {
  return <Result />;
}
