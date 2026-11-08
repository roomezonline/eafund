using MiniBank.Web.Models;

namespace MiniBank.Web.Services
{
    public static class PostingTemplateClassifier
    {
        public enum Kind
        {
            General = 0,
            Deposit = 1,
            Loan = 2
        }

        // الگوی وام از روی منابع مبلغ اصل/جریمه تشخیص داده می‌شود؛
        // الگوی سپرده الگویی است که بُعد عضو دارد و منبع اصل/جریمه ندارد.
        public static Kind Classify(IEnumerable<PostingTemplateLine>? lines)
        {
            var list = lines?.ToList() ?? new List<PostingTemplateLine>();
            if (list.Count == 0)
                return Kind.General;

            if (list.Any(l => l.AmountSource == 2 || l.AmountSource == 6))
                return Kind.Loan;

            if (list.Any(l => l.AllowMemberDimension))
                return Kind.Deposit;

            return Kind.General;
        }

        // دامنه الگو: Scope = 1 اعضایی و 2 عمومی است؛ اگر خالی باشد از روی خطوط تشخیص داده می‌شود.
        // الگوهای وام/سپرده به عضو وابسته‌اند و الگوی بدون بُعد عضو، عمومی است.
        public static bool IsMemberScoped(PostingTemplate? template, IEnumerable<PostingTemplateLine>? lines)
        {
            if (template?.Scope == 1)
                return true;
            if (template?.Scope == 2)
                return false;

            return Classify(template, lines) != Kind.General;
        }

        // CategoryCode در تعریف الگو: 1 = واریز سپرده، 2 = پرداخت وام.
        // اگر دسته خالی بود، از خطوط الگو استنباط می‌شود.
        public static Kind Classify(PostingTemplate? template, IEnumerable<PostingTemplateLine>? lines)
        {
            if (template?.CategoryCode == 2)
                return Kind.Loan;

            var inferred = Classify(lines);
            if (inferred == Kind.Loan)
                return Kind.Loan;

            if (template?.CategoryCode == 1)
                return Kind.Deposit;

            return inferred;
        }

        public static string KindLabel(Kind kind) => kind switch
        {
            Kind.Loan => "وام",
            Kind.Deposit => "سپرده",
            _ => "عمومی"
        };

        // PurposeType ذخیره‌شده روی تخصیص (قرارداد موجود سیستم): 1 سپرده، 2 قسط وام.
        public static byte ToPurposeType(Kind kind) => kind switch
        {
            Kind.Loan => 2,
            Kind.Deposit => 1,
            _ => 0
        };
    }
}
