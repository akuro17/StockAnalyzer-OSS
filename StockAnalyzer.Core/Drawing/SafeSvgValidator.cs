using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Xml;
using StockAnalyzer.Core.Models.Drawing;

namespace StockAnalyzer.Core.Drawing;

public sealed record SafeSvgValidationResult(bool IsValid, string? ErrorCode, string? Message)
{
    public static SafeSvgValidationResult Success() => new(true, null, null);
    public static SafeSvgValidationResult Failure(string code, string message) => new(false, code, message);
}

/// <summary>
/// Hardened static SVG sanitizer/validator that inspects declarative vector SVG icons prior
/// to decoding. Prohibits DTD/XXE, scripts, event-handler attributes, foreignObject, and external references.
/// </summary>
public static class SafeSvgValidator
{
    public const string EmptySvgCode = "SVG_EMPTY";
    public const string SvgSizeExceededCode = "SVG_SIZE_EXCEEDED";
    public const string InvalidXmlOrDtdCode = "SVG_INVALID_XML_OR_DTD";
    public const string InvalidRootCode = "SVG_INVALID_ROOT";
    public const string DisallowedElementCode = "SVG_DISALLOWED_ELEMENT";
    public const string DisallowedAttributeCode = "SVG_DISALLOWED_ATTRIBUTE";

    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    private static readonly HashSet<string> AllowedElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "svg", "g", "path", "rect", "circle", "ellipse", "line", "polyline", "polygon",
        "defs", "linearGradient", "radialGradient", "stop"
    };

    public static SafeSvgValidationResult Validate(string? svgXml)
    {
        if (string.IsNullOrWhiteSpace(svgXml))
        {
            return SafeSvgValidationResult.Failure(EmptySvgCode, "SVG content must not be empty.");
        }

        int utf8ByteCount = Encoding.UTF8.GetByteCount(svgXml);
        if (utf8ByteCount > TransformedGroupLimits.MaxSvgBytes)
        {
            return SafeSvgValidationResult.Failure(
                SvgSizeExceededCode,
                $"SVG payload size {utf8ByteCount} bytes exceeds limit {TransformedGroupLimits.MaxSvgBytes} bytes.");
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = TransformedGroupLimits.MaxSvgBytes,
            MaxCharactersFromEntities = 0,
            IgnoreComments = true,
            IgnoreProcessingInstructions = false
        };

        try
        {
            using var stringReader = new StringReader(svgXml);
            using var reader = XmlReader.Create(stringReader, settings);
            bool sawRoot = false;

            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.ProcessingInstruction)
                {
                    return SafeSvgValidationResult.Failure(InvalidXmlOrDtdCode, $"Processing instruction '<?{reader.Name}?>' is prohibited.");
                }

                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                string localName = reader.LocalName;
                if (!sawRoot)
                {
                    sawRoot = true;
                    if (!localName.Equals("svg", StringComparison.OrdinalIgnoreCase))
                    {
                        return SafeSvgValidationResult.Failure(InvalidRootCode, $"Root element must be <svg>, found <{localName}>.");
                    }
                }

                string ns = reader.NamespaceURI;
                if (!string.IsNullOrEmpty(ns) && !string.Equals(ns, SvgNamespace, StringComparison.OrdinalIgnoreCase))
                {
                    return SafeSvgValidationResult.Failure(DisallowedElementCode, $"Disallowed XML namespace '{ns}' on <{localName}>.");
                }

                if (!AllowedElements.Contains(localName))
                {
                    return SafeSvgValidationResult.Failure(DisallowedElementCode, $"SVG element <{localName}> is not in the safe allowlist.");
                }

                if (reader.HasAttributes)
                {
                    for (int i = 0; i < reader.AttributeCount; i++)
                    {
                        reader.MoveToAttribute(i);
                        string attrName = reader.Name;
                        string attrLocal = reader.LocalName;
                        string attrValue = reader.Value ?? string.Empty;

                        if (string.Equals(reader.NamespaceURI, XmlnsNamespace, StringComparison.OrdinalIgnoreCase) ||
                            attrName.Equals("xmlns", StringComparison.OrdinalIgnoreCase) ||
                            attrName.StartsWith("xmlns:", StringComparison.OrdinalIgnoreCase))
                        {
                            if (!string.Equals(attrValue, SvgNamespace, StringComparison.OrdinalIgnoreCase) &&
                                !string.Equals(attrValue, "http://www.w3.org/1999/xlink", StringComparison.OrdinalIgnoreCase))
                            {
                                return SafeSvgValidationResult.Failure(DisallowedAttributeCode, $"Disallowed xmlns target '{attrValue}'.");
                            }
                            continue;
                        }

                        if (attrLocal.StartsWith("on", StringComparison.OrdinalIgnoreCase) ||
                            attrLocal.Equals("href", StringComparison.OrdinalIgnoreCase))
                        {
                            return SafeSvgValidationResult.Failure(DisallowedAttributeCode, $"SVG attribute '{attrName}' is prohibited.");
                        }

                        if (ContainsUnsafeAttributeValue(attrValue))
                        {
                            return SafeSvgValidationResult.Failure(DisallowedAttributeCode, $"SVG attribute '{attrName}' contains disallowed URI or script value.");
                        }
                    }

                    reader.MoveToElement();
                }
            }

            return sawRoot
                ? SafeSvgValidationResult.Success()
                : SafeSvgValidationResult.Failure(InvalidRootCode, "SVG document contained no root element.");
        }
        catch (XmlException ex)
        {
            return SafeSvgValidationResult.Failure(InvalidXmlOrDtdCode, ex.Message);
        }
    }

    private static bool ContainsUnsafeAttributeValue(string value) =>
        value.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
        || value.Contains("data:", StringComparison.OrdinalIgnoreCase)
        || value.Contains("http://", StringComparison.OrdinalIgnoreCase)
        || value.Contains("https://", StringComparison.OrdinalIgnoreCase)
        || value.Contains("file://", StringComparison.OrdinalIgnoreCase)
        || value.Contains(@"\\", StringComparison.Ordinal)
        || value.Contains("url(", StringComparison.OrdinalIgnoreCase);
}
