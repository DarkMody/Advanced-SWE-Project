using System.Xml;
using System.Xml.Linq;

namespace AquaCo.Mock.Soap;

/// <summary>Reads and writes the SOAP-style XML AquaCo speaks. Namespaces on incoming messages are ignored.</summary>
public static class SoapEnvelope
{
    public const string SoapNs = "http://schemas.xmlsoap.org/soap/envelope/";
    public const string AquaNs = "http://aquaco.example/water";

    /// <summary>Parses an envelope and returns the first element inside soap:Body (the operation).</summary>
    public static bool TryParse(string xml, out XElement operation, out string error)
    {
        operation = null!;
        error = "";

        XDocument doc;
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = true };
            using var reader = XmlReader.Create(new StringReader(xml), settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            error = "Malformed XML: " + ex.Message;
            return false;
        }

        if (doc.Root is not { } envelope || envelope.Name.LocalName != "Envelope")
        {
            error = "Root element must be a SOAP Envelope.";
            return false;
        }

        var body = envelope.Elements().FirstOrDefault(e => e.Name.LocalName == "Body");
        var op = body?.Elements().FirstOrDefault();
        if (op is null)
        {
            error = "SOAP Body must contain an operation element.";
            return false;
        }

        operation = op;
        return true;
    }

    /// <summary>Text of a direct child element (trimmed), or null if it is missing.</summary>
    public static string? Field(XElement operation, string name) =>
        operation.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

    /// <summary>Builds a response envelope. Fields with a null value are left out.</summary>
    public static string Response(string operationName, params (string Name, string? Value)[] fields)
    {
        XNamespace soap = SoapNs;
        XNamespace aqua = AquaNs;

        var op = new XElement(aqua + operationName,
            fields.Where(f => f.Value is not null).Select(f => new XElement(aqua + f.Name, f.Value)));

        return Serialize(new XElement(soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", SoapNs),
            new XElement(soap + "Body", op)));
    }

    public static string Fault(string faultCode, string faultString)
    {
        XNamespace soap = SoapNs;

        return Serialize(new XElement(soap + "Envelope",
            new XAttribute(XNamespace.Xmlns + "soap", SoapNs),
            new XElement(soap + "Body",
                new XElement(soap + "Fault",
                    new XElement("faultcode", faultCode),
                    new XElement("faultstring", faultString)))));
    }

    private static string Serialize(XElement root) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>" + root.ToString(SaveOptions.DisableFormatting);
}
