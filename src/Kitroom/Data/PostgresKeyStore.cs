using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

namespace Kitroom.Data;

/// <summary>Keeps the cookie encryption keys in the database, because free hosts wipe the disk on restart.</summary>
public sealed class PostgresKeyStore(Database db) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements() =>
        db.Read(s => s.All("SELECT xml FROM data_keys ORDER BY id")).GetAwaiter().GetResult()
            .Select(r => XElement.Parse(r.Get<string>("xml"))).ToList();

    public void StoreElement(XElement element, string friendlyName) =>
        db.Write(s => s.Run("INSERT INTO data_keys (xml) VALUES (@xml)", new { xml = element.ToString(SaveOptions.DisableFormatting) }))
            .GetAwaiter().GetResult();
}
