import "./globals.css";
import type { ReactNode } from "react";
export const metadata = { title: "Rezerv Checkout", description: "2C2P sandbox checkout assessment" };
export default function RootLayout({ children }: { children: ReactNode }) {
  return (<html lang="en"><body><main className="mx-auto max-w-xl px-4 py-10">{children}</main></body></html>);
}
