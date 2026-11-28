namespace SaigonBite.Services
{
    public class PricingService
    {
        public PricingResult Calculate(
            decimal subtotal,
            decimal quietKitchenDiscount,
            decimal voucherDiscount,
            decimal deliveryFee,
            decimal rushHourSurcharge,
            decimal heavyRainSurcharge)
        {
            // Delivery fee được miễn nếu subtotal >= 300,000
            if (subtotal >= 300000)
            {
                deliveryFee = 0;
            }

            // F = S - Q - V
            decimal discountedSubtotal =
                subtotal - quietKitchenDiscount - voucherDiscount;

            // Raw Total = F + D + R + R2
            decimal rawTotal =
                discountedSubtotal
                + deliveryFee
                + rushHourSurcharge
                + heavyRainSurcharge;

            // Làm tròn đến 1,000 VND
            decimal finalTotal =
                Math.Round(
                    rawTotal / 1000,
                    MidpointRounding.AwayFromZero
                ) * 1000;

            return new PricingResult
            {
                Subtotal = subtotal,
                QuietKitchenDiscount = quietKitchenDiscount,
                VoucherDiscount = voucherDiscount,
                DeliveryFee = deliveryFee,
                RushHourSurcharge = rushHourSurcharge,
                HeavyRainSurcharge = heavyRainSurcharge,
                RawTotal = rawTotal,
                FinalTotal = finalTotal
            };
        }

        public decimal CalculateDeliveryFee(decimal distanceKm)
        {
            if (distanceKm < 0.1m)
            {
                throw new InvalidOperationException(
                    "Khoảng cách giao hàng tối thiểu là 0.1 km.");
            }

            if (distanceKm > 8m)
            {
                throw new InvalidOperationException(
                    "Khoảng cách giao hàng không được vượt quá 8 km.");
            }

            decimal units = Math.Ceiling(distanceKm / 0.1m);

            return units * 1000m;
        }
    }
}