namespace MiniBank.Web.Services
{
    /// <summary>
    /// سیاست واحد پول در کل سیستم.
    /// واحد پول «ریال» است و هیچ مبلغی اعشار ندارد؛ همه‌جا (وام، سند، تخصیص، پرداخت)
    /// باید از همین متد گرد شود تا مبالغ سند و وام همیشه یکسان باشند.
    /// </summary>
    public static class Money
    {
        /// <summary>تعداد رقم اعشار مجاز برای مبالغ (ریال = صفر).</summary>
        public const int Decimals = 0;

        /// <summary>کوچک‌ترین واحد قابل ثبت (یک ریال).</summary>
        public const decimal MinimumUnit = 1m;

        /// <summary>گرد کردن مبلغ به ریال.</summary>
        public static decimal Round(decimal value)
            => Math.Round(value, Decimals, MidpointRounding.AwayFromZero);

        /// <summary>مبلغ غیرمنفی و گردشده به ریال.</summary>
        public static decimal NonNegative(decimal value)
            => value <= 0m ? 0m : Round(value);

        /// <summary>آیا مبلغ دقیقاً یک عدد صحیح ریالی است؟</summary>
        public static bool IsWhole(decimal value)
            => value == Round(value);

        /// <summary>آیا مبلغ قابل ثبت است؟ (حداقل یک ریال)</summary>
        public static bool IsPayable(decimal value)
            => Round(value) >= MinimumUnit;
    }
}
