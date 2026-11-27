import type { TradeDoc } from '$lib/types';

/** Number people see: a purchase shows the vendor's own bill number when one was entered. */
export function docNumber(d: Pick<TradeDoc, 'invoice_number' | 'bill_number' | 'vendor_bill_number'>): string {
	if (d.invoice_number) return d.invoice_number;
	return d.vendor_bill_number?.trim() || d.bill_number || '';
}
