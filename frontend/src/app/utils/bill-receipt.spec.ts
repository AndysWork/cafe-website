import { DineInBill } from '../models/dine-in.model';
import { WaiterTakeawayOrder } from '../services/takeaway.service';
import { renderDineInBill, renderTakeawayBill } from './bill-receipt';

describe('bill-receipt', () => {
  const item = (name: string, quantity: number, unitPrice: number, extra: Record<string, unknown> = {}) =>
    ({ name, quantity, unitPrice, totalPrice: quantity * unitPrice, ...extra });

  const bill = (overrides: Partial<DineInBill> = {}): DineInBill => ({
    sessionId: 's1', outletId: 'o1', outletName: 'Salt Lake', tableNumber: 'T4',
    customerName: 'Ravi', waiterName: 'Gourab', status: 'bill_requested', paymentStatus: 'unpaid',
    amountPaid: 0, amountDue: 230, paymentEntries: [], voidRequests: [], timeline: [],
    rounds: [
      { status: 'served', items: [item('Masala Chai', 2, 30), item('Veg Grilled Sandwich Extra Cheese', 1, 120)] },
      { status: 'served', items: [item('Masala Chai', 1, 30), item('Cold Coffee', 1, 80, { selectedVariantName: 'Large' })] },
      { status: 'cancelled', items: [item('Brownie', 5, 100)] }
    ] as any,
    totalItemsCount: 5, subtotal: 290, discountAmount: 60, couponCode: 'SAVE60', loyaltyPointsUsed: 0,
    loyaltyDiscountAmount: 0, taxAmount: 0, grandTotal: 230, createdAt: '2025-01-01T10:00:00Z',
    canAddItems: false, canRequestBill: false, ...overrides
  });

  const text = (lines: { text: string }[]) => lines.map(line => line.text);

  it('fits every line within 32 columns for 58 mm paper', () => {
    const lines = text(renderDineInBill(bill()));
    expect(lines.every(line => line.length <= 32)).toBeTrue();
  });

  it('merges repeated items across rounds and leaves cancelled rounds out', () => {
    const output = text(renderDineInBill(bill())).join('\n');
    expect(output).toMatch(/Masala Chai\s+3\s+90\.00/);
    expect(output).not.toContain('Brownie');
    expect(output).toContain('(Large)');
    expect(output).toContain('Discount (SAVE60)');
    expect(output).toContain('Table   : T4');
    expect(output).toContain('Waiter  : Gourab');
  });

  it('wraps long item names onto the next line', () => {
    const lines = text(renderDineInBill(bill()));
    const index = lines.findIndex(line => line.startsWith('Veg Grilled'));
    expect(lines[index]).toContain('120.00');
    expect(lines[index + 1].trim().length).toBeGreaterThan(0);
  });

  it('shows the balance due for an unpaid bill and payments for a settled one', () => {
    expect(text(renderDineInBill(bill())).join('\n')).toMatch(/BALANCE DUE\s+230\.00/);

    const paid = text(renderDineInBill(bill({
      status: 'paid', paymentStatus: 'paid', amountPaid: 230, amountDue: 0, invoiceNumber: 'INV-9',
      paymentEntries: [{ amount: 230, paymentMethod: 'upi-qr', status: 'confirmed' } as any]
    }))).join('\n');
    expect(paid).toContain('PAID BILL');
    expect(paid).toContain('Bill no : INV-9');
    expect(paid).toMatch(/Paid \(UPI\)\s+230\.00/);
    expect(paid).toContain('*** PAID IN FULL ***');
  });

  it('supports 48 columns for 80 mm paper', () => {
    const lines = text(renderDineInBill(bill(), 48));
    expect(lines.every(line => line.length <= 48)).toBeTrue();
    expect(lines).toContain('-'.repeat(48));
  });

  it('shows order adjustments and a revised balance on a closed bill', () => {
    const output = text(renderDineInBill(bill({
      status: 'paid', paymentStatus: 'paid', orderAdjustments: -20,
      grandTotal: 210, amountPaid: 180, amountDue: 30
    }))).join('\n');
    expect(output).toMatch(/Order adjustments\s+-20\.00/);
    expect(output).toMatch(/BALANCE DUE\s+30\.00/);
    expect(output).not.toContain('PAID BILL');
    expect(output).not.toContain('PAID IN FULL');
  });

  it('renders a takeaway bill with token, packaging and payment state', () => {
    const order: WaiterTakeawayOrder = {
      orderId: 'o1', token: 'K-007', status: 'ready', customerName: 'Asha', phoneNumber: '9999999999',
      subtotal: 40, packagingCharge: 10, total: 50, paymentStatus: 'pending', createdAt: '2025-01-01T10:00:00Z',
      items: [{ name: 'Tea', quantity: 2, unitPrice: 20, total: 40, addOns: [] } as any]
    };
    const due = text(renderTakeawayBill(order, 'Salt Lake')).join('\n');
    expect(due).toContain('TOKEN: K-007');
    expect(due).toMatch(/Packaging\s+10\.00/);
    expect(due).toMatch(/AMOUNT DUE\s+50\.00/);

    const paid = text(renderTakeawayBill({ ...order, paymentStatus: 'paid', paymentMethod: 'cash_at_counter' })).join('\n');
    expect(paid).toContain('TAKEAWAY BILL - PAID');
    expect(paid).toMatch(/Paid \(Cash\)\s+50\.00/);
  });

  it('shows the HAPPY10 discount on takeaway bills', () => {
    const receipt = text(renderTakeawayBill({
      orderId: 'happy', token: 'K-1', status: 'pending', couponCode: 'HAPPY10', discountAmount: 10,
      subtotal: 100, packagingCharge: 0, total: 90, paymentStatus: 'pending', createdAt: '', items: []
    })).join('\n');
    expect(receipt).toMatch(/HAPPY10 \(10%\)\s+-10\.00/);
    expect(receipt).toMatch(/TOTAL\s+Rs\.90\.00/);
  });

  for (const width of [32, 48] as const) {
    it(`shows the whole-table HAPPY10 name, rate and savings once on ${width}-column bills`, () => {
      const lines = renderDineInBill(bill({
        tableDiscountType: 'happy10', subtotal: 290, couponCode: 'HAPPY10', discountAmount: 29,
        staffDiscountAmount: 0, familyDiscountAmount: 0, orderAdjustments: 0,
        grandTotal: 261, amountDue: 261
      }), width);
      const output = text(lines).join('\n');
      expect(output.match(/HAPPY10 \(10%\)/g)?.length).toBe(1);
      expect(output).toMatch(/HAPPY10 \(10%\)\s+-29\.00/);
      expect(output).toMatch(/TOTAL\s+Rs\.261\.00/);
      expect(output).not.toContain('Staff discount');
      expect(output).not.toContain('Family discount');
      expect(lines.every(line => line.text.length <= width)).toBeTrue();
    });
  }

  it('labels staff discounts on dine-in and takeaway receipts without duplicate adjustments', () => {
    const dineIn = text(renderDineInBill(bill({
      subtotal: 100, staffDiscountAmount: 20, discountAmount: 0, orderAdjustments: 0,
      loyaltyDiscountAmount: 0, grandTotal: 80, amountDue: 80
    }))).join('\n');
    expect(dineIn).toMatch(/Staff discount \(20%\)\s+-20\.00/);
    expect(dineIn).not.toContain('Order adjustments');
    expect(dineIn).toMatch(/TOTAL\s+Rs\.80\.00/);
    const takeaway = text(renderTakeawayBill({
      orderId: 'staff', token: 'K-1', status: 'pending', isStaffOrder: true,
      staffDiscountAmount: 22, subtotal: 100, packagingCharge: 10, total: 88,
      paymentStatus: 'unpaid', createdAt: '2026-03-02T10:00:00Z', items: []
    })).join('\n');
    expect(takeaway).toMatch(/Staff discount \(20%\)\s+-22\.00/);
    expect(takeaway).toMatch(/TOTAL\s+Rs\.88\.00/);
  });

  it('labels 30% family savings on both receipts without duplicate deductions or overflowing narrow paper', () => {
    const dineIn = renderDineInBill(bill({
      subtotal: 100, familyDiscountAmount: 30, discountAmount: 0, orderAdjustments: 0,
      loyaltyDiscountAmount: 0, grandTotal: 70, amountDue: 70
    }));
    const takeaway = renderTakeawayBill({
      orderId: 'family', token: 'K-1', status: 'pending', isFamilyOrder: true,
      familyDiscountAmount: 33, subtotal: 100, packagingCharge: 10, total: 77,
      paymentStatus: 'unpaid', createdAt: '2026-03-02T10:00:00Z', items: []
    });
    expect(text(dineIn).join('\n')).toMatch(/Family discount \(30%\)\s+-30\.00/);
    expect(text(dineIn).join('\n')).not.toContain('Order adjustments');
    expect(text(dineIn).join('\n')).toMatch(/TOTAL\s+Rs\.70\.00/);
    expect(text(takeaway).join('\n')).toMatch(/Family discount \(30%\)\s+-33\.00/);
    expect(text(takeaway).join('\n')).toMatch(/TOTAL\s+Rs\.77\.00/);
    expect([...dineIn, ...takeaway].every(line => line.text.length <= 32)).toBeTrue();
  });
});
