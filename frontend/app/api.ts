export const API = process.env.NEXT_PUBLIC_API_URL ?? "http://localhost:8080";
export type Customer = { id: number; firstName: string; lastName: string; email: string };
export type Product = { id: number; name: string; description: string; price: number; currency: string; paymentType: string };
export type Card = { id: number; maskedCardNo: string };
export type Transaction = {
  invoiceNo: string; status: string; amount: number; currency: string; productName: string;
  customerId: number; productId: number; paymentChannel: string | null;
  maskedCardNo: string | null; respCode: string | null; respDesc: string | null;
};
export async function getJson<T>(path: string): Promise<T> {
  const res = await fetch(`${API}${path}`, { cache: "no-store" });
  if (!res.ok) throw new Error((await res.json().catch(() => ({}))).title ?? `Request failed (${res.status})`);
  return res.json();
}
