export function staffOrderDiscount(gross: number): number {
  return orderDiscount(gross, 0.2);
}

export function familyOrderDiscount(gross: number): number {
  return orderDiscount(gross, 0.3);
}

function orderDiscount(gross: number, rate: number): number {
  return Math.round((Math.max(0, gross) * rate + Number.EPSILON) * 100) / 100;
}
