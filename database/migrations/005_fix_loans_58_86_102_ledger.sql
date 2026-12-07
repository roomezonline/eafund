/*
  اصلاح هدفمند داده برای وام‌های ۵۸، ۸۶ و ۱۰۲
  ------------------------------------------------------------------
  دامنه: فقط همین سه وام. هیچ سند حسابداری و هیچ رکورد تاریخی دیگری
  تغییر نمی‌کند (بدون گرد کردن مبالغ قدیمی، بدون دست زدن به ژورنال‌ها).

  مشکلات:
    * وام ۸۶ / قسط ۱۸۳۹ و وام ۵۸ / قسط ۱۲۹۳: تخصیص جریمهٔ صفر
      (PaymentId=560 و 559) باعث شده قسط بعدی «نیمه‌پرداخت» با مبلغ صفر شود.
    * وام ۱۰۲ / پرداخت ۵۷۰: سند ۱۶۵۰ (JournalId=12320) خط جریمهٔ
      ۵۸۷۳۹.۷۳ ریال دارد اما تخصیص جریمه برای قسط ۲۳۶۹ ثبت نشده بود.

  این اسکریپت idempotent است و در یک تراکنش اجرا می‌شود.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRY
    BEGIN TRANSACTION;

    /* --------------------------------------------------------------
       ۱) وام ۸۶ و ۵۸: حذف تخصیص صفر و برگرداندن قسط به «پرداخت‌نشده»
    -------------------------------------------------------------- */
    DELETE FROM dbo.LoanPaymentAllocations
    WHERE PaymentId IN (559, 560)
      AND ABS(Amount) < 1;

    UPDATE dbo.LoanInstallments
    SET PaidPrincipal = 0,
        PaidInterest  = 0,
        PaidPenalty   = 0,
        Status        = 1
    WHERE InstallmentId IN (1293, 1839)
      AND LoanId IN (58, 86)
      AND (PaidPrincipal + PaidInterest + PaidPenalty) = 0;

    /* --------------------------------------------------------------
       ۲) وام ۱۰۲: درج تخصیص جریمهٔ جاافتادهٔ پرداخت ۵۷۰ (قسط ۲۳۶۹)
          مبلغ جریمهٔ سند ۵۸۷۳۹.۷۳ است؛ با سیاست واحد پول → ۵۸۷۴۰ ریال
    -------------------------------------------------------------- */
    IF EXISTS (SELECT 1 FROM dbo.LoanPayments WHERE PaymentId = 570 AND LoanId = 102)
       AND EXISTS (SELECT 1 FROM dbo.LoanInstallments WHERE InstallmentId = 2369 AND LoanId = 102)
       AND NOT EXISTS (
            SELECT 1 FROM dbo.LoanPaymentAllocations
            WHERE PaymentId = 570 AND InstallmentId = 2369 AND Type = 1
       )
    BEGIN
        INSERT INTO dbo.LoanPaymentAllocations (PaymentId, InstallmentId, Type, Amount, CreatedAt)
        VALUES (570, 2369, 1, 58740, SYSUTCDATETIME());
    END

    /* مبلغ پرداخت ۵۷۰ با مجموع تخصیص‌های واقعی (اصل + سود + جریمه) هم‌تراز می‌شود */
    UPDATE p
    SET Amount = x.Total
    FROM dbo.LoanPayments p
    CROSS APPLY (
        SELECT SUM(a.Amount) AS Total
        FROM dbo.LoanPaymentAllocations a
        WHERE a.PaymentId = p.PaymentId
          AND a.Type IN (1, 2, 3)
    ) x
    WHERE p.PaymentId = 570
      AND x.Total IS NOT NULL
      AND p.Amount <> x.Total;

    /* --------------------------------------------------------------
       ۳) بازسازی مبالغ پرداخت‌شده و وضعیت اقساط فقط برای دو وام ۸۶ و ۱۰۲
          (مرجع: تخصیص‌های پرداخت — همان منطق LoanLedger.ReconcileAsync)
    -------------------------------------------------------------- */
    UPDATE li
    SET
        PaidPrincipal = ISNULL(x.PaidPrincipal, 0),
        PaidInterest  = ISNULL(x.PaidInterest, 0),
        PaidPenalty   = ISNULL(x.PaidPenalty, 0),
        Status = CASE
            WHEN (ISNULL(x.PaidPrincipal, 0) + ISNULL(x.PaidInterest, 0))
                 >= (li.PrincipalAmount + li.InterestAmount) - 0.5 THEN 3
            WHEN (ISNULL(x.PaidPrincipal, 0) + ISNULL(x.PaidInterest, 0) + ISNULL(x.PaidPenalty, 0)) >= 1 THEN 2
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
    WHERE li.LoanId IN (58, 86, 102);

    /* --------------------------------------------------------------
       ۴) وضعیت کل دو وام (فقط ۸۶ و ۱۰۲) — سایر وام‌ها دست‌نخورده
    -------------------------------------------------------------- */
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
    CROSS APPLY (
        SELECT COUNT(1) AS RemainingCount
        FROM dbo.LoanInstallments
        WHERE LoanId = l.LoanId AND Status <> 3
    ) r
    CROSS APPLY (
        SELECT CASE WHEN EXISTS (SELECT 1 FROM dbo.LoanPayments WHERE LoanId = l.LoanId) THEN 1 ELSE 0 END AS HasPayments
    ) p
    CROSS APPLY (
        SELECT CASE WHEN EXISTS (
            SELECT 1 FROM dbo.vw_ApprovedJournals j
            WHERE j.Notes LIKE '%LoanDisburse%'
              AND j.Notes LIKE CONCAT('%Loan:', l.LoanId, '%')
        ) THEN 1 ELSE 0 END AS HasDisbursement
    ) d
    WHERE l.LoanId IN (58, 86, 102)
      AND l.Status IN (2, 3, 4, 5);

    COMMIT TRANSACTION;
    PRINT N'✅ اصلاح وام‌های ۵۸، ۸۶ و ۱۰۲ انجام شد (اسناد و داده‌های دیگر تغییر نکردند).';
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0
        ROLLBACK TRANSACTION;

    PRINT N'❌ خطا: ' + ERROR_MESSAGE();
    THROW;
END CATCH;
