namespace ActionJackson.Core.Pricing;

// The one way an amount of money is rounded: to cents, a midpoint away from zero. Every amount the calculators
// round goes through here, so the public price and the admin's cannot round differently.
public static class Money
{
    // The most a numeric(12,2) column holds (the quote and line amounts).
    public const decimal Max = 9_999_999_999.99m;

    public static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    // True for a whole number of cents: the validators refuse an amount with more decimals instead of rounding it for the client.
    public static bool IsCents(decimal amount) => decimal.Round(amount, 2) == amount;
}
