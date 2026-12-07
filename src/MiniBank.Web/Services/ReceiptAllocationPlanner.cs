using Dapper;
using MiniBank.Web.Infrastructure;
using MiniBank.Web.Models;

namespace MiniBank.Web.Services
{
    public static class ReceiptAllocationModes
    {
        public const byte Fixed = 0;
        // مبلغ وام به‌صورت خودکار از مانده اقساط محاسبه می‌شود.
        public const byte LoanAuto = 1;
        // مبلغ از باقیمانده کل رسید پس از کسر سایر تخصیص‌ها پر می‌شود.
        public const byte Remainder = 2;
        // سپرده بدون مبلغ دستی: سهم مساوی از باقیمانده بین همه ردیف‌های سپرده بدون مبلغ.
        public const byte AmountShare = 3;
    }

    public sealed class ReceiptAllocationPlanRow
    {
        public int SortOrder { get; set; }
        public long? MemberId { get; set; }
        public int PostingTemplateId { get; set; }
        public byte AmountMode { get; set; }
        public decimal Amount { get; set; }
    }

    public sealed class PlannedReceiptAllocation
    {
        public int SortOrder { get; set; }
        public long MemberId { get; set; }
        public string MemberName { get; set; } = string.Empty;
        public int PostingTemplateId { get; set; }
        public string TemplateName { get; set; } = string.Empty;
        public PostingTemplateClassifier.Kind Kind { get; set; }
        public byte PurposeType { get; set; }
        public byte AmountMode { get; set; }
        // مبلغ نقدی تخصیص‌یافته از رسید؛ برای وام شامل اصل + سود + جریمه.
        public decimal Amount { get; set; }
        public decimal Principal { get; set; }
        public decimal Interest { get; set; }
        public decimal Penalty { get; set; }
        public long? LoanId { get; set; }
        // دوره اقساط پرداخت‌شده برای شرح خط، مثل «مهر ۱۴۰۴» یا «مهر تا آذر ۱۴۰۴»
        public string PeriodLabel { get; set; } = string.Empty;
        public int InstallmentCount { get; set; }
    }

    public sealed class ReceiptAllocationPlan
    {
        public List<PlannedReceiptAllocation> Allocations { get; } = new();
        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
        public decimal TotalAmount { get; set; }
        public decimal AllocatedAmount { get; set; }
        public decimal RemainderAmount { get; set; }
        public decimal PenaltyAmount { get; set; }
        public bool HasPenalty => PenaltyAmount > 0.01m;
        public bool IsValid => Errors.Count == 0 && Allocations.Count > 0;
    }

    // موتور مشترک «تخصیص مبلغ رسید به چند الگو/عضو» برای مرحله ۱ و ۲.
    // اولویت همیشه با وام است؛ باقیمانده به الگوهای سپرده می‌رسد.
    public sealed class ReceiptAllocationPlanner
    {
        private readonly IDbConnectionFactory _factory;

        public ReceiptAllocationPlanner(IDbConnectionFactory factory)
        {
            _factory = factory;
        }

        public async Task<ReceiptAllocationPlan> BuildAsync(
            IReadOnlyList<ReceiptAllocationPlanRow> rows,
            decimal totalAmount,
            DateTime journalDate,
            bool includePenalty = true)
        {
            var plan = new ReceiptAllocationPlan
            {
                TotalAmount = Math.Max(0m, totalAmount)
            };

            if (rows is null || rows.Count == 0)
            {
                plan.Errors.Add("هیچ ردیف تخصیصی تعریف نشده است.");
                return plan;
            }

            using var connection = await _factory.CreateConnectionAsync();

            var templates = (await connection.QueryAsync<PostingTemplate>(
                "SELECT PostingTemplateId, TemplateName, IsActive, CategoryCode FROM dbo.PostingTemplates"))
                .ToDictionary(t => t.PostingTemplateId);

            var templateLines = (await connection.QueryAsync<PostingTemplateLine>(
                "SELECT * FROM dbo.PostingTemplateLines"))
                .GroupBy(l => l.PostingTemplateId)
                .ToDictionary(g => g.Key, g => g.OrderBy(l => l.LineNo).ToList());

            var memberIds = rows.Where(r => r.MemberId.HasValue && r.MemberId.Value > 0)
                .Select(r => r.MemberId!.Value)
                .Distinct()
                .ToList();

            var memberNames = memberIds.Count == 0
                ? new Dictionary<long, string>()
                : (await connection.QueryAsync<dynamic>(
                    "SELECT MemberId, FirstName, LastName FROM dbo.Members WHERE MemberId IN @ids",
                    new { ids = memberIds }))
                  .ToDictionary(
                      m => (long)m.MemberId,
                      m => $"{m.FirstName} {m.LastName}".Trim());

            var resolved = new List<(ReceiptAllocationPlanRow Row, PostingTemplateClassifier.Kind Kind, PostingTemplate Template)>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var row in rows.OrderBy(r => r.SortOrder))
            {
                if (!row.MemberId.HasValue || row.MemberId.Value <= 0)
                {
                    plan.Errors.Add($"ردیف {row.SortOrder + 1}: عضو انتخاب نشده است.");
                    continue;
                }

                if (!templates.TryGetValue(row.PostingTemplateId, out var template))
                {
                    plan.Errors.Add($"ردیف {row.SortOrder + 1}: الگوی حسابداری یافت نشد.");
                    continue;
                }

                templateLines.TryGetValue(template.PostingTemplateId, out var lines);
                var kind = PostingTemplateClassifier.Classify(template, lines);

                var duplicateKey = $"{row.MemberId.Value}:{row.PostingTemplateId}";
                if (!seen.Add(duplicateKey))
                {
                    plan.Errors.Add($"ردیف {row.SortOrder + 1}: برای این عضو و این الگو ردیف تکراری ثبت شده است.");
                    continue;
                }

                if (row.AmountMode == ReceiptAllocationModes.Remainder && kind == PostingTemplateClassifier.Kind.Loan)
                {
                    plan.Errors.Add($"ردیف {row.SortOrder + 1}: «باقیمانده» فقط برای الگوهای سپرده مجاز است.");
                    continue;
                }

                resolved.Add((row, kind, template));
            }

            if (plan.Errors.Count > 0)
                return plan;

            var remainderRows = resolved.Count(r => r.Row.AmountMode == ReceiptAllocationModes.Remainder);
            if (remainderRows > 1)
            {
                plan.Errors.Add("فقط یک ردیف می‌تواند «باقیمانده» باشد.");
                return plan;
            }

            var loanRows = resolved
                .Where(r => r.Kind == PostingTemplateClassifier.Kind.Loan)
                .OrderBy(r => r.Row.SortOrder)
                .ToList();

            var otherRows = resolved
                .Where(r => r.Kind != PostingTemplateClassifier.Kind.Loan)
                .OrderBy(r => r.Row.SortOrder)
                .ToList();

            // هر عضو فقط یک وام فعال دارد؛ دو ردیف وام برای یک عضو باعث پرداخت دوباره همان اقساط می‌شود.
            var duplicateLoanMembers = loanRows
                .GroupBy(r => r.Row.MemberId!.Value)
                .Where(g => g.Count() > 1)
                .Select(g => g.Key)
                .ToList();

            if (duplicateLoanMembers.Count > 0)
            {
                var duplicateNames = string.Join("، ", duplicateLoanMembers.Select(id =>
                    memberNames.TryGetValue(id, out var duplicateName) ? duplicateName : id.ToString()));
                plan.Errors.Add($"برای هر عضو فقط یک ردیف وام مجاز است ({duplicateNames}).");
                return plan;
            }

            var pool = plan.TotalAmount;

            static bool IsExplicitManualAmount(ReceiptAllocationPlanRow row)
                => row.AmountMode == ReceiptAllocationModes.Fixed && row.Amount > 0m;

            async Task AddLoanAllocationAsync(
                (ReceiptAllocationPlanRow Row, PostingTemplateClassifier.Kind Kind, PostingTemplate Template) item,
                bool isAuto)
            {
                var row = item.Row;
                var memberId = row.MemberId!.Value;
                var memberName = memberNames.TryGetValue(memberId, out var name) ? name : memberId.ToString();

                var loan = await connection.QueryFirstOrDefaultAsync<Loan>(
                    "SELECT TOP 1 * FROM dbo.Loans WHERE MemberId = @memberId AND Status = 3 ORDER BY LoanId DESC",
                    new { memberId });

                if (loan is null || loan.LoanId <= 0)
                {
                    plan.Errors.Add($"برای «{memberName}» وام فعالی برای پرداخت یافت نشد.");
                    return;
                }

                var installments = (await connection.QueryAsync<LoanInstallment>(
                    "SELECT * FROM dbo.LoanInstallments WHERE LoanId = @loanId ORDER BY InstallmentNo",
                    new { loanId = loan.LoanId })).ToList();

                var outstanding = installments.Sum(i =>
                    Math.Max(0m, i.PrincipalAmount - i.PaidPrincipal) +
                    Math.Max(0m, i.InterestAmount - i.PaidInterest));

                if (outstanding <= 0m)
                {
                    plan.Warnings.Add($"وام «{memberName}» مانده‌ای برای پرداخت ندارد.");
                    return;
                }

                // بدون مبلغ: فقط اقساط سررسیدشده (یا قسط بعدی) از باقیمانده رسید پرداخت می‌شود؛
                // با مبلغ دستی: دقیقاً همان مبلغ.
                var autoTarget = isAuto ? ResolveAutoLoanTarget(installments, journalDate.Date) : 0m;
                var cap = isAuto ? Math.Min(autoTarget, pool) : Math.Min(row.Amount, pool);
                if (cap <= 0m)
                {
                    plan.Warnings.Add($"مبلغی برای پرداخت وام «{memberName}» باقی نماند.");
                    return;
                }

                // اگر الگو خط جریمه (AmountSource = 6) نداشته باشد، جریمه‌ای هم در سند ثبت نمی‌شود
                // تا سند تولیدشده متوازن بماند.
                var templateSupportsPenalty =
                    templateLines.TryGetValue(item.Template.PostingTemplateId, out var penaltyLines) &&
                    penaltyLines.Any(l => l.AmountSource == 6);

                var split = AllocateLoan(
                    installments,
                    cap,
                    loan.PenaltyAnnualRatePercent,
                    journalDate.Date,
                    includePenalty && templateSupportsPenalty);

                // جریمه از سود سپرده عضو (حساب ۲۲۰۲) کسر می‌شود و از مبلغ نقدی رسید مصرف نمی‌شود.
                var cash = split.Principal + split.Interest;
                if (cash <= 0.01m)
                {
                    plan.Warnings.Add($"مبلغ کافی برای پرداخت وام «{memberName}» باقی نماند.");
                    return;
                }

                if (isAuto && cash < autoTarget - 0.01m)
                    plan.Warnings.Add($"باقیمانده رسید برای پرداخت اقساط وام «{memberName}» کافی نبود؛ {Round(cash):N0} ریال از اقساط پرداخت شد.");
                else if (!isAuto && row.Amount > pool + 0.01m)
                    plan.Warnings.Add($"مبلغ دستی وام «{memberName}» از باقیمانده رسید بیشتر بود و به {Round(cash):N0} ریال محدود شد.");
                else if (!isAuto && row.Amount > outstanding + 0.01m)
                    plan.Warnings.Add($"مبلغ دستی وام «{memberName}» از مانده اقساط بیشتر بود؛ فقط {Round(cash):N0} ریال صرف وام شد و مابقی به سپرده‌ها می‌رسد.");

                plan.Allocations.Add(new PlannedReceiptAllocation
                {
                    SortOrder = row.SortOrder,
                    MemberId = memberId,
                    MemberName = memberName,
                    PostingTemplateId = item.Template.PostingTemplateId,
                    TemplateName = item.Template.TemplateName,
                    Kind = item.Kind,
                    PurposeType = PostingTemplateClassifier.ToPurposeType(item.Kind),
                    AmountMode = isAuto ? ReceiptAllocationModes.LoanAuto : ReceiptAllocationModes.Fixed,
                    Amount = Round(cash),
                    Principal = Round(split.Principal),
                    Interest = Round(split.Interest),
                    Penalty = RoundRial(split.Penalty),
                    LoanId = loan.LoanId,
                    PeriodLabel = BuildInstallmentPeriodLabel(split.Rows),
                    InstallmentCount = split.Rows.Count
                });

                plan.PenaltyAmount += RoundRial(split.Penalty);
                pool = Math.Max(0m, pool - Round(cash));
            }

            void AddDepositAllocation(
                (ReceiptAllocationPlanRow Row, PostingTemplateClassifier.Kind Kind, PostingTemplate Template) item,
                decimal amount,
                byte amountMode)
            {
                if (amount <= 0.01m)
                    return;

                var memberId = item.Row.MemberId!.Value;
                var memberName = memberNames.TryGetValue(memberId, out var name) ? name : memberId.ToString();

                // الگوی دسته «سود سپرده» مبلغش سود است، نه اصل؛ منبع «سود سپرده» در ثبت سند
                // باید این مبلغ را ببیند و منبع «اصل سپرده» صفر بماند.
                var isInterest = item.Template.CategoryCode == 3;

                plan.Allocations.Add(new PlannedReceiptAllocation
                {
                    SortOrder = item.Row.SortOrder,
                    MemberId = memberId,
                    MemberName = memberName,
                    PostingTemplateId = item.Template.PostingTemplateId,
                    TemplateName = item.Template.TemplateName,
                    Kind = item.Kind,
                    PurposeType = PostingTemplateClassifier.ToPurposeType(item.Kind),
                    AmountMode = amountMode,
                    Amount = Round(amount),
                    Principal = isInterest ? 0m : Round(amount),
                    Interest = isInterest ? Round(amount) : 0m
                });

                pool = Math.Max(0m, pool - Round(amount));
            }

            var explicitLoans = loanRows.Where(r => IsExplicitManualAmount(r.Row)).ToList();
            var autoLoans = loanRows.Where(r => !IsExplicitManualAmount(r.Row)).ToList();
            var explicitDeposits = otherRows.Where(r => IsExplicitManualAmount(r.Row)).ToList();
            var remainderCandidates = otherRows.Where(r => r.Row.AmountMode == ReceiptAllocationModes.Remainder).ToList();
            var hasRemainderRow = remainderCandidates.Count > 0;
            var remainderRow = hasRemainderRow ? remainderCandidates[0] : default;
            var autoDeposits = otherRows
                .Where(r => r.Row.AmountMode != ReceiptAllocationModes.Remainder && !IsExplicitManualAmount(r.Row))
                .ToList();

            // ۱) مبالغ دستی: ابتدا وام‌ها سپس سپرده‌ها؛ مبلغی که کاربر وارد کرده دقیقاً همان مبلغ پرداخت می‌شود.
            foreach (var item in explicitLoans)
                await AddLoanAllocationAsync(item, isAuto: false);

            foreach (var item in explicitDeposits)
            {
                var row = item.Row;
                var main = memberNames.TryGetValue(row.MemberId!.Value, out var explicitName)
                    ? explicitName
                    : row.MemberId.Value.ToString();
                var amount = Math.Max(0m, row.Amount);

                if (amount > pool + 0.01m)
                {
                    plan.Warnings.Add(
                        $"مبلغ ردیف «{main} / {item.Template.TemplateName}» از باقیمانده رسید بیشتر بود و به {pool:N0} ریال محدود شد.");
                    amount = pool;
                }

                if (amount <= 0m)
                {
                    plan.Warnings.Add($"باقیمانده‌ای برای «{main} / {item.Template.TemplateName}» نماند.");
                    continue;
                }

                AddDepositAllocation(item, amount, ReceiptAllocationModes.Fixed);
            }

            // ۲) وام‌های بدون مبلغ: به ترتیب ردیف‌ها از باقیمانده رسید، تا سقف مانده اقساط هر وام.
            foreach (var item in autoLoans)
                await AddLoanAllocationAsync(item, isAuto: true);

            // ۳) سپرده‌ها: اگر «باقیمانده» انتخاب شده باشد کل مانده به همان ردیف می‌رسد،
            //    وگرنه بین همه ردیف‌های سپرده بدون مبلغ به‌صورت مساوی تقسیم می‌شود.
            if (hasRemainderRow)
            {
                if (autoDeposits.Count > 0)
                {
                    plan.Warnings.Add(
                        "چون یک ردیف «باقیمانده» انتخاب شده است، ردیف‌های سپرده بدون مبلغ سهم مساوی نمی‌گیرند؛ برای تقسیم مساوی تیک «باقیمانده» را بردارید.");
                }

                var remainder = Round(pool);
                if (remainder <= 0.01m)
                {
                    var remainderMember = memberNames.TryGetValue(remainderRow.Row.MemberId!.Value, out var remainderName)
                        ? remainderName
                        : remainderRow.Row.MemberId.Value.ToString();
                    plan.Warnings.Add($"باقیمانده‌ای برای «{remainderMember} / {remainderRow.Template.TemplateName}» نماند.");
                }
                else
                {
                    AddDepositAllocation(remainderRow, remainder, ReceiptAllocationModes.Remainder);
                }

                pool = 0m;
            }
            else if (autoDeposits.Count > 0)
            {
                var poolForDeposits = Round(pool);
                if (poolForDeposits <= 0.01m)
                {
                    plan.Warnings.Add("باقیمانده‌ای برای تقسیم بین ردیف‌های سپرده نماند.");
                }
                else
                {
                    var count = autoDeposits.Count;
                    // تقسیم مساوی؛ اختلاف گِرد به ردیف اول اضافه می‌شود تا جمع دقیقاً برابر باقیمانده شود.
                    var share = Math.Floor(poolForDeposits / count * 100m) / 100m;
                    var residue = Round(poolForDeposits - share * count);

                    for (var index = 0; index < count; index++)
                    {
                        var amount = index == 0 ? share + residue : share;
                        var item = autoDeposits[index];

                        if (amount <= 0.01m)
                        {
                            var skippedMember = memberNames.TryGetValue(item.Row.MemberId!.Value, out var skippedName)
                                ? skippedName
                                : item.Row.MemberId.Value.ToString();
                            plan.Warnings.Add($"باقیمانده برای «{skippedMember} / {item.Template.TemplateName}» کافی نبود.");
                            continue;
                        }

                        AddDepositAllocation(item, amount, ReceiptAllocationModes.AmountShare);
                    }
                }
            }

            plan.Allocations.Sort((a, b) => a.SortOrder.CompareTo(b.SortOrder));
            plan.AllocatedAmount = Round(plan.Allocations.Sum(a => a.Amount));
            plan.RemainderAmount = Round(Math.Max(0m, plan.TotalAmount - plan.AllocatedAmount));
            plan.PenaltyAmount = Round(plan.PenaltyAmount);

            if (plan.RemainderAmount > 0.01m)
            {
                plan.Warnings.Add($"مبلغ {plan.RemainderAmount:N0} ریال از رسید به هیچ الگویی تخصیص نیافت.");
            }

            if (plan.Allocations.Count == 0)
                plan.Errors.Add("هیچ تخصیص معتبری برای ثبت وجود ندارد.");

            return plan;
        }

        private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

        // جریمه در واحد ریال (بدون اعشار) محاسبه و ثبت می‌شود تا با مبالغ اقساط وام هم‌خوان باشد.
        private static decimal RoundRial(decimal value) => Math.Round(value, 0, MidpointRounding.AwayFromZero);

        private static readonly string[] PersianMonthNames =
        {
            "فروردین", "اردیبهشت", "خرداد", "تیر", "مرداد", "شهریور",
            "مهر", "آبان", "آذر", "دی", "بهمن", "اسفند"
        };

        // دوره اقساط پرداخت‌شده را برای شرح خط می‌سازد؛ یک قسط: «مهر ۱۴۰۴»، چند قسط: «مهر تا آذر ۱۴۰۴».
        private static string BuildInstallmentPeriodLabel(IReadOnlyList<InstallmentPayment> payments)
        {
            if (payments.Count == 0)
                return string.Empty;

            var calendar = new System.Globalization.PersianCalendar();
            var dates = payments.Select(p => p.Installment.DueDate.Date).OrderBy(d => d).ToList();

            string Label(DateTime date)
                => $"{PersianMonthNames[calendar.GetMonth(date) - 1]} {calendar.GetYear(date)}";

            var first = Label(dates[0]);
            var last = Label(dates[^1]);
            return string.Equals(first, last, StringComparison.Ordinal) ? first : $"{first} تا {last}";
        }

        private static LoanSplit AllocateLoan(
            IReadOnlyList<LoanInstallment> installments,
            decimal cap,
            decimal penaltyAnnualRatePercent,
            DateTime journalDate,
            bool includePenalty)
        {
            var split = SplitPrincipalInterest(installments, cap);
            var penalty = includePenalty
                ? CalculatePenalty(split, penaltyAnnualRatePercent, journalDate)
                : 0m;

            // جریمه از سقف نقدی رسید کسر نمی‌شود؛ فقط به‌صورت جداگانه در سند ثبت می‌شود
            // (بدهکار ۲۲۰۲ / بستانکار ۴۱۰۲) تا سند متوازن بماند.
            return new LoanSplit(split.Rows, split.Principal, split.Interest, penalty);
        }

        // مبلغ خودکار وام = اقساط سررسیدشده تا تاریخ سند؛ اگر قسط سررسیدشده‌ای نباشد، فقط قسط بعدی.
        // این‌طوری مبلغ اضافه رسید برای سپرده‌ها می‌ماند و کل وام یک‌جا تسویه نمی‌شود.
        private static decimal ResolveAutoLoanTarget(IReadOnlyList<LoanInstallment> installments, DateTime journalDate)
        {
            var pending = installments
                .OrderBy(i => i.InstallmentNo)
                .Select(i => new
                {
                    DueDate = i.DueDate.Date,
                    Remaining = Math.Max(0m, i.PrincipalAmount - i.PaidPrincipal) +
                                Math.Max(0m, i.InterestAmount - i.PaidInterest)
                })
                .Where(x => x.Remaining > 0.01m)
                .ToList();

            if (pending.Count == 0)
                return 0m;

            var dueAmount = pending
                .Where(x => x.DueDate <= journalDate.Date)
                .Sum(x => x.Remaining);

            return dueAmount > 0.01m ? dueAmount : pending[0].Remaining;
        }

        private static InstallmentSplit SplitPrincipalInterest(
            IReadOnlyList<LoanInstallment> installments,
            decimal cap)
        {
            var result = new InstallmentSplit();
            var remaining = Math.Max(0m, cap);

            foreach (var inst in installments.OrderBy(i => i.InstallmentNo))
            {
                if (remaining <= 0m)
                    break;

                var remainingPrincipal = Math.Max(0m, inst.PrincipalAmount - inst.PaidPrincipal);
                var remainingInterest = Math.Max(0m, inst.InterestAmount - inst.PaidInterest);
                if (remainingPrincipal <= 0m && remainingInterest <= 0m)
                    continue;

                // ابتدا سود، سپس اصل (هم‌راستا با پیشنهاد تخصیص موجود)
                var payInterest = Math.Min(remainingInterest, remaining);
                remaining -= payInterest;

                var payPrincipal = Math.Min(remainingPrincipal, remaining);
                remaining -= payPrincipal;

                var isFullySettled =
                    payInterest >= remainingInterest - 0.01m &&
                    payPrincipal >= remainingPrincipal - 0.01m;

                result.Rows.Add(new InstallmentPayment
                {
                    Installment = inst,
                    Principal = payPrincipal,
                    Interest = payInterest,
                    IsFullySettled = isFullySettled
                });
                result.Principal += payPrincipal;
                result.Interest += payInterest;
            }

            return result;
        }

        private static decimal CalculatePenalty(
            InstallmentSplit split,
            decimal penaltyAnnualRatePercent,
            DateTime journalDate)
        {
            if (penaltyAnnualRatePercent <= 0m)
                return 0m;

            var dailyRate = (penaltyAnnualRatePercent / 100m) / 365m;
            var total = 0m;

            foreach (var payment in split.Rows.Where(r => r.IsFullySettled))
            {
                var dueDate = payment.Installment.DueDate.Date;
                var overdueDays = Math.Max(0, (journalDate.Date - dueDate).Days);
                if (overdueDays <= 0)
                    continue;

                var baseAmount =
                    Math.Max(0m, payment.Installment.PrincipalAmount - payment.Installment.PaidPrincipal) +
                    Math.Max(0m, payment.Installment.InterestAmount - payment.Installment.PaidInterest);

                var required = baseAmount * dailyRate * overdueDays;
                required = RoundRial(Math.Max(0m, required - Math.Max(0m, payment.Installment.PaidPenalty)));
                total += required;
            }

            return RoundRial(total);
        }

        private sealed class InstallmentSplit
        {
            public List<InstallmentPayment> Rows { get; } = new();
            public decimal Principal { get; set; }
            public decimal Interest { get; set; }
        }

        private sealed class InstallmentPayment
        {
            public LoanInstallment Installment { get; set; } = new();
            public decimal Principal { get; set; }
            public decimal Interest { get; set; }
            public bool IsFullySettled { get; set; }
        }

        private sealed class LoanSplit
        {
            public LoanSplit(List<InstallmentPayment> rows, decimal principal, decimal interest, decimal penalty)
            {
                Rows = rows;
                Principal = principal;
                Interest = interest;
                Penalty = penalty;
            }

            public List<InstallmentPayment> Rows { get; }
            public decimal Principal { get; }
            public decimal Interest { get; }
            public decimal Penalty { get; }
        }
    }
}
