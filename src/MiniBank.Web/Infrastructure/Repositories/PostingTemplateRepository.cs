using Dapper;
using System.Data;
using MiniBank.Web.Models;

namespace MiniBank.Web.Infrastructure.Repositories
{
    public class PostingTemplateRepository
    {
        private readonly IDbConnection _db;
        public PostingTemplateRepository(IDbConnection db) { _db = db; }

        public async Task<IEnumerable<PostingTemplate>> GetAllAsync(bool onlyActive = true, byte? category = null)
        {
            var where = new List<string>();
            if (onlyActive) where.Add("IsActive = 1");
            if (category.HasValue) where.Add("CategoryCode = @category");
            var whereSql = where.Count > 0 ? (" WHERE " + string.Join(" AND ", where)) : string.Empty;
            var sql = $"SELECT PostingTemplateId, TemplateName, IsActive, CategoryCode, Scope FROM dbo.PostingTemplates{whereSql} ORDER BY TemplateName";
            return await _db.QueryAsync<PostingTemplate>(sql, new { category });
        }

        public async Task<int> CreateAsync(string templateName)
        {
            // جدول PostingTemplates تریگر Audit دارد؛ OUTPUT بدون INTO با تریگر فعال خطا می‌دهد.
            const string sql = @"
INSERT INTO dbo.PostingTemplates (TemplateName, IsActive) VALUES (@templateName, 1);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            return await _db.ExecuteScalarAsync<int>(sql, new { templateName });
        }

        // Overload with CategoryCode
        public async Task<int> CreateAsync(string templateName, byte? categoryCode)
        {
            return await CreateAsync(templateName, categoryCode, isActive: true);
        }

        public async Task<int> CreateAsync(string templateName, byte? categoryCode, bool isActive, byte? scope = null)
        {
            // جدول PostingTemplates تریگر Audit دارد؛ OUTPUT بدون INTO با تریگر فعال خطا می‌دهد.
            const string sql = @"
INSERT INTO dbo.PostingTemplates (TemplateName, IsActive, CategoryCode, Scope) VALUES (@templateName, @isActive, @categoryCode, @scope);
SELECT CAST(SCOPE_IDENTITY() AS int);";
            return await _db.ExecuteScalarAsync<int>(sql, new { templateName, categoryCode, isActive, scope });
        }

        public async Task<bool> UpdateTemplateAsync(int postingTemplateId, string templateName, byte? categoryCode, byte? scope = null, bool? isActive = null)
        {
            var sql = isActive.HasValue
                ? @"UPDATE dbo.PostingTemplates SET TemplateName = @templateName, CategoryCode = @categoryCode, Scope = @scope, IsActive = @isActive WHERE PostingTemplateId = @postingTemplateId"
                : @"UPDATE dbo.PostingTemplates SET TemplateName = @templateName, CategoryCode = @categoryCode, Scope = @scope WHERE PostingTemplateId = @postingTemplateId";
            var rows = await _db.ExecuteAsync(sql, new
            {
                postingTemplateId,
                templateName,
                categoryCode,
                scope,
                isActive = isActive ?? false
            });
            return rows > 0;
        }

        public async Task<bool> SetActiveAsync(int postingTemplateId, bool isActive)
        {
            const string sql = @"UPDATE dbo.PostingTemplates SET IsActive = @isActive WHERE PostingTemplateId = @postingTemplateId";
            var rows = await _db.ExecuteAsync(sql, new { postingTemplateId, isActive });
            return rows > 0;
        }

        public async Task<IEnumerable<PostingTemplateLine>> GetLinesAsync(int postingTemplateId)
        {
            const string sql = @"
SELECT ptl.[PostingTemplateLineId], ptl.[PostingTemplateId], ptl.[LineNo], ptl.[AccountId], ptl.[SubsidiaryAccountId], ptl.[OperationalAccountId], ptl.[Side], ptl.[AmountSource], ptl.[FixedAmount], ptl.[AllowMemberDimension], ptl.[Description],
       a.[Code] AS AccountCode, a.[Name] AS AccountName
FROM dbo.[PostingTemplateLines] ptl
JOIN dbo.[Accounts] a ON a.[AccountId] = ptl.[AccountId]
WHERE ptl.[PostingTemplateId] = @postingTemplateId
ORDER BY ptl.[LineNo]";
            return await _db.QueryAsync<PostingTemplateLine>(sql, new { postingTemplateId });
        }

        public async Task<int> AddLineAsync(PostingTemplateLine line)
        {
            const string sql = @"
INSERT INTO dbo.PostingTemplateLines ([PostingTemplateId], [LineNo], [AccountId], [SubsidiaryAccountId], [OperationalAccountId], [Side], [AmountSource], [FixedAmount], [AllowMemberDimension], [Description])
OUTPUT INSERTED.PostingTemplateLineId
VALUES (@PostingTemplateId, @LineNo, @AccountId, @SubsidiaryAccountId, @OperationalAccountId, @Side, @AmountSource, @FixedAmount, @AllowMemberDimension, @Description)";
            return await _db.ExecuteScalarAsync<int>(sql, line);
        }

        public async Task<bool> UpdateLineAsync(PostingTemplateLine line)
        {
            const string sql = @"
UPDATE dbo.PostingTemplateLines 
SET [LineNo] = @LineNo, 
    [AccountId] = @AccountId, 
    [SubsidiaryAccountId] = @SubsidiaryAccountId,
    [OperationalAccountId] = @OperationalAccountId,
    [Side] = @Side, 
    [AmountSource] = @AmountSource, 
    [FixedAmount] = @FixedAmount,
    [AllowMemberDimension] = @AllowMemberDimension,
    [Description] = @Description
WHERE [PostingTemplateLineId] = @PostingTemplateLineId";
            var rows = await _db.ExecuteAsync(sql, line);
            return rows > 0;
        }

        // Check if a posting template is referenced by any transactions or allocations
        public async Task<bool> IsTemplateUsedAsync(int postingTemplateId)
        {
            const string sql = @"
                SELECT CASE WHEN EXISTS(
                    SELECT 1 FROM dbo.Transactions WHERE PostingTemplateId = @postingTemplateId
                    UNION ALL
                    SELECT 1 FROM dbo.HouseholdReceiptAllocations WHERE PostingTemplateId = @postingTemplateId
                ) THEN 1 ELSE 0 END";
            var used = await _db.ExecuteScalarAsync<int>(sql, new { postingTemplateId });
            return used == 1;
        }

        public async Task<bool> DeleteLineAsync(int postingTemplateLineId)
        {
            const string sql = "DELETE FROM dbo.PostingTemplateLines WHERE PostingTemplateLineId = @postingTemplateLineId";
            var rows = await _db.ExecuteAsync(sql, new { postingTemplateLineId });
            return rows > 0;
        }

        public async Task<bool> DeleteTemplateAsync(int postingTemplateId)
        {
            // حذف تمام خطوط الگو ابتدا (به دلیل Foreign Key)
            const string deleteLinesSQL = "DELETE FROM dbo.PostingTemplateLines WHERE PostingTemplateId = @postingTemplateId";
            await _db.ExecuteAsync(deleteLinesSQL, new { postingTemplateId });

            // حذف خود الگو
            const string deleteTemplateSQL = "DELETE FROM dbo.PostingTemplates WHERE PostingTemplateId = @postingTemplateId";
            var rows = await _db.ExecuteAsync(deleteTemplateSQL, new { postingTemplateId });
            return rows > 0;
        }

        // Check if an account is referenced by any posting template line
        public async Task<PostingTemplate?> GetByIdAsync(int postingTemplateId)
        {
            const string sql = "SELECT PostingTemplateId, TemplateName, IsActive, CategoryCode, Scope FROM dbo.PostingTemplates WHERE PostingTemplateId = @postingTemplateId";
            return await _db.QueryFirstOrDefaultAsync<PostingTemplate>(sql, new { postingTemplateId });
        }

        public async Task<bool> IsAccountUsedInTemplatesAsync(long accountId)
        {
            const string sql = @"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.PostingTemplateLines WHERE AccountId = @accountId) THEN 1 ELSE 0 END";
            var used = await _db.ExecuteScalarAsync<int>(sql, new { accountId });
            return used == 1;
        }

        // Optional: return count of usages
        public async Task<int> CountAccountUsagesAsync(long accountId)
        {
            const string sql = @"SELECT COUNT(1) FROM dbo.PostingTemplateLines WHERE AccountId = @accountId";
            return await _db.ExecuteScalarAsync<int>(sql, new { accountId });
        }
    }
}
