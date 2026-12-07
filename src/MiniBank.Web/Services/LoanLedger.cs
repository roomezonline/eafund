using Dapper;
using System.Data;

namespace MiniBank.Web.Services
{
    /// <summary>
    /// هم‌ترازسازی دفتر وام با تخصیص‌های پرداخت.
    ///
    /// مرجع نهایی مبالغ پرداخت‌شده، جدول LoanPaymentAllocations است؛ این سرویس بعد از هر
    /// پرداخت/برگشت سند:
    ///   ۱) تخصیص‌های کسری (کمتر از یک ریال) را حذف می‌کند،
    ///   ۲) PaidPrincipal/PaidInterest/PaidPenalty هر قسط را از تخصیص‌ها بازسازی می‌کند،
    ///   ۳) وضعیت قسط را از روی همان مبالغ تعیین می‌کند (هیچ‌وقت «نیمه‌پرداخت با مبلغ صفر» نمی‌ماند)،
    ///   ۴) وضعیت کل وام را به‌روز می‌کند.
    /// </summary>
    public static class LoanLedger
    {
        public static async Task ReconcileAsync(IDbConnection connection, long loanId, IDbTransaction? tx = null)
        {
            if (loanId <= 0)
                return;

            // ۱) باقی‌مانده‌های زیر یک ریال (نتیجه گرد کردن جریمه/سود) حذف می‌شوند.
            await connection.ExecuteAsync(@"
DELETE a
FROM dbo.LoanPaymentAllocations a
INNER JOIN dbo.LoanPayments p ON p.PaymentId = a.PaymentId
WHERE p.LoanId = @loanId
  AND ABS(a.Amount) < 1;", new { loanId }, tx);

            // ۲ و ۳) بازسازی مبالغ پرداخت‌شده و وضعیت هر قسط از روی تخصیص‌ها.
            await connection.ExecuteAsync(@"
UPDATE li
SET
  PaidPrincipal = ISNULL(x.PaidPrincipal, 0),
  PaidInterest  = ISNULL(x.PaidInterest, 0),
  PaidPenalty   = ISNULL(x.PaidPenalty, 0),
  Status = CASE
    WHEN (ISNULL(x.PaidPrincipal,0) + ISNULL(x.PaidInterest,0)) >= (li.PrincipalAmount + li.InterestAmount) - 0.5 THEN 3
    WHEN (ISNULL(x.PaidPrincipal,0) + ISNULL(x.PaidInterest,0) + ISNULL(x.PaidPenalty,0)) >= 1 THEN 2
    ELSE 1
  END
FROM dbo.LoanInstallments li
OUTER APPLY (
  SELECT
    SUM(CASE WHEN a.Type = 3 THEN a.Amount ELSE 0 END) AS PaidPrincipal,
    SUM(CASE WHEN a.Type = 2 THEN a.Amount ELSE 0 END) AS PaidInterest,
    SUM(CASE WHEN a.Type = 1 THEN a.Amount ELSE 0 END) AS PaidPenalty
  FROM dbo.LoanPaymentAllocations a
  INNER JOIN dbo.LoanPayments p ON p.PaymentId = a.PaymentId
  WHERE p.LoanId = li.LoanId
    AND a.InstallmentId = li.InstallmentId
) x
WHERE li.LoanId = @loanId;", new { loanId }, tx);

            // ۴) وضعیت کل وام (۲=آماده پرداخت، ۳=پرداخت‌شده، ۵=تسویه).
            await connection.ExecuteAsync(@"
UPDATE l
SET
  Status = CASE
    WHEN r.RemainingCount <= 0 THEN 5
    WHEN p.HasPayments = 1 THEN 3
    WHEN d.HasDisbursement = 1 THEN 3
    ELSE 2
  END,
  UpdatedAt = GETUTCDATE()
FROM dbo.Loans l
CROSS APPLY (SELECT COUNT(1) AS RemainingCount FROM dbo.LoanInstallments WHERE LoanId = l.LoanId AND Status <> 3) r
CROSS APPLY (SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.LoanPayments WHERE LoanId = l.LoanId) THEN 1 ELSE 0 END AS HasPayments) p
CROSS APPLY (
  SELECT CASE WHEN EXISTS (
    SELECT 1
    FROM dbo.vw_ApprovedJournals j
    WHERE j.Notes LIKE '%LoanDisburse%'
      AND j.Notes LIKE CONCAT('%Loan:', l.LoanId, '%')
  ) THEN 1 ELSE 0 END AS HasDisbursement
) d
WHERE l.LoanId = @loanId
  AND l.Status IN (2, 3, 4, 5);", new { loanId }, tx);
        }
    }
}
