export interface SubscriptionEarnings {
  revenue: number;
  payments: { id: string; outletId: string; customerName?: string; planName: string; date: string; amount: number }[];
  deliveries: { subscriptionId: string; outletId: string; customerName?: string; date: string; deliveredAt?: string; items: {
    menuItemId: string; name: string; category?: string; quantity: number; unitPrice: number;
  }[] }[];
}

export const emptySubscriptionEarnings = (): SubscriptionEarnings => ({ revenue: 0, payments: [], deliveries: [] });
