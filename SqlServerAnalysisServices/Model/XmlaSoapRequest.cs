namespace SqlServerAnalysisServices.Model
{
    public record XmlaSoapRequest
    {
        public string Request { get; init; }
        public XmlaSoapSettings Settings { get; init; }
    }

    public record XmlaSoapSettings
    {
        public AnalysisServiceIdentity Identity { get; init; }
    }
}