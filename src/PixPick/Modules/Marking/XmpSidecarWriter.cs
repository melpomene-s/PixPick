using System.IO;
using System.Xml;

namespace PixPick.Modules.Marking;

public sealed class XmpSidecarWriter : IDisposable
{
    public void QueueWrite(string rawPath, int rating)
    {
        if (rating <= 0)
        {
            return;
        }

        try
        {
            WriteOrUpdateXmp(rawPath, rating);
        }
        catch
        {
            // ignored
        }
    }

    public void Dispose()
    {
        // no-op
    }

    private static void WriteOrUpdateXmp(string rawPath, int rating)
    {
        var xmpPath = Path.ChangeExtension(rawPath, ".xmp");
        var doc = new XmlDocument();
        doc.PreserveWhitespace = true;

        if (File.Exists(xmpPath))
        {
            doc.Load(xmpPath);
        }
        else
        {
            const string template = "<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description xmlns:xmp='http://ns.adobe.com/xap/1.0/'/></rdf:RDF></x:xmpmeta>";
            doc.LoadXml(template);
        }

        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("rdf", "http://www.w3.org/1999/02/22-rdf-syntax-ns#");
        ns.AddNamespace("xmp", "http://ns.adobe.com/xap/1.0/");

        var desc = doc.SelectSingleNode("//rdf:Description", ns) as XmlElement;
        if (desc is null)
        {
            var rdf = doc.SelectSingleNode("//rdf:RDF", ns);
            if (rdf is null)
            {
                return;
            }

            desc = doc.CreateElement("rdf", "Description", "http://www.w3.org/1999/02/22-rdf-syntax-ns#");
            desc.SetAttribute("xmlns:xmp", "http://www.w3.org/2000/xmlns/", "http://ns.adobe.com/xap/1.0/");
            rdf.AppendChild(desc);
        }

        desc.SetAttribute("Rating", "http://ns.adobe.com/xap/1.0/", MathCompat.Clamp(rating, 1, 5).ToString());

        using var writer = XmlWriter.Create(xmpPath, new XmlWriterSettings
        {
            Indent = true,
            OmitXmlDeclaration = false
        });
        doc.Save(writer);
    }
}


