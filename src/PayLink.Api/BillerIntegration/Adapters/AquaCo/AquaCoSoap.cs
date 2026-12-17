using System.Xml;
using System.Xml.Linq;

namespace PayLink.Api.BillerIntegration.Adapters.AquaCo;

// AquaCo speaks SOAP-style XML. Building and reading it stays in this folder.

internal sealed record AquaCoReply(bool IsFault, IReadOnlyDictionary<string, string> Fields)
{
    public string? this[string name] => Fields.TryGetValue(name, out var value) ? value : null;

    public string ResultCode => this["ResultCode"] ?? "";

    public string? ResultMessage => this["ResultMessage"];
}

internal static class AquaCoSoap
{
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Aqua = "http://aquaco.example/water";

    public static string Request(string operation, params (string Name, string Value)[] fields)
    {
        var body = new XElement(Aqua + operation, fields.Select(f => new XElement(Aqua + f.Name, f.Value)));
        var envelope = new XElement(Soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", Soap.NamespaceName),
            new XElement(Soap + "Body", body));
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + envelope.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>Reads the first element inside soap:Body as a flat set of fields. Returns null if it is not a SOAP envelope.</summary>
    public static AquaCoReply? Parse(string xml)
    {
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            var envelope = XDocument.Load(reader).Root;
            if (envelope is null || envelope.Name.LocalName != "Envelope")
                return null;

            var first = envelope.Elements().FirstOrDefault(e => e.Name.LocalName == "Body")?.Elements().FirstOrDefault();
            if (first is null)
                return null;

            var fields = first.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value.Trim());
            return new AquaCoReply(first.Name.LocalName == "Fault", fields);
        }
        catch (XmlException)
        {
            return null;
        }
    }
}
