namespace MiniBank.Web.Models
{
    public class PostingTemplate
    {
        public int PostingTemplateId { get; set; }
        public string TemplateName { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public byte? CategoryCode { get; set; }
        // دامنه الگو: 1 = اعضایی، 2 = عمومی؛ خالی = تشخیص خودکار از روی خطوط
        public byte? Scope { get; set; }
    }
}
