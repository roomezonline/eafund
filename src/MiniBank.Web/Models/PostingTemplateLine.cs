namespace MiniBank.Web.Models
{
    public class PostingTemplateLine
    {
        public int PostingTemplateLineId { get; set; }
        public int PostingTemplateId { get; set; }
        public int LineNo { get; set; }
        public long AccountId { get; set; } // GL Account (حساب حسابداری)
        public long? SubsidiaryAccountId { get; set; } // Subsidiary Account (تفصیلی زیرمجموعه معین)
        public long? OperationalAccountId { get; set; } // Operational Account (حساب عملیاتی - بانکی/صندوق)
        public byte Side { get; set; } // 1=Debit, 2=Credit
        // 1=مبلغ کل، 2=اصل وام، 3=سود وام، 6=جریمه تاخیر قسط، 9=اصل سپرده، 10=سود سپرده
        // (4=Fee، 5=Tax، 7=Commission و 8=FixedAmount فقط برای خواندن ردیف‌های قدیمی نگه داشته شده‌اند)
        public byte AmountSource { get; set; }
        public decimal? FixedAmount { get; set; }
        public bool AllowMemberDimension { get; set; }

        // شرح ثابت خط سند؛ اگر خالی باشد، شرح خودکار هنگام صدور سند استفاده می‌شود.
        public string? Description { get; set; }

        // Convenience
        public string? AccountCode { get; set; }
        public string? AccountName { get; set; }
    }
}
