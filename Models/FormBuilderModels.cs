namespace CipherTrack.Models
{
    public class FormQuestionItem
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Placeholder { get; set; } = "";
        public string Type { get; set; } = "text";
        public bool Required { get; set; } = true;
        public List<string> Options { get; set; } = new();
    }

    public class FormSettingsItem
    {
        public bool AllowAnonymous { get; set; } = true;
        public bool SingleResponse { get; set; } = true;
        public string Deadline { get; set; } = "";
    }
}
