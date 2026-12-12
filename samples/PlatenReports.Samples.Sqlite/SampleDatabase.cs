using Microsoft.Data.Sqlite;

namespace PlatenReports.Samples.Sqlite;

/// <summary>Creates and seeds the sample's SQLite file. The only code here that writes.</summary>
public sealed class SampleDatabase(string path)
{
    private static readonly Guid TenantA = DemoTenant.TenantId;
    private static readonly Guid TenantB = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    /// <summary>The database file.</summary>
    public string Path { get; } = path;

    /// <summary>Creates the file with sample data if it does not exist yet.</summary>
    public void EnsureCreated()
    {
        if (File.Exists(Path))
        {
            return;
        }

        using var db = new SqliteConnection($"Data Source={Path};Mode=ReadWriteCreate;Pooling=False");
        db.Open();
        using var tx = db.BeginTransaction();
        Exec(db, """
            CREATE TABLE Sites (Id TEXT PRIMARY KEY, TenantId TEXT NOT NULL, Name TEXT NOT NULL);
            CREATE TABLE WorkOrders (
              Id TEXT PRIMARY KEY, TenantId TEXT NOT NULL, SiteId TEXT NOT NULL REFERENCES Sites(Id),
              Number TEXT NOT NULL, Title TEXT NOT NULL, Status TEXT NOT NULL,
              CreatedAt TEXT NOT NULL,   -- UTC, 'yyyy-MM-dd HH:mm:ss'
              DueDate TEXT NOT NULL);    -- a calendar date, 'yyyy-MM-dd'
            CREATE TABLE WorkOrderLines (
              WorkOrderId TEXT NOT NULL REFERENCES WorkOrders(Id), TenantId TEXT NOT NULL,
              LineNo INTEGER NOT NULL, Description TEXT NOT NULL, Quantity REAL NOT NULL, UnitPrice REAL NOT NULL);
            """);

        var siteA = Guid.Parse("5a000000-0000-0000-0000-000000000001");
        var siteB = Guid.Parse("5b000000-0000-0000-0000-000000000002");
        Exec(db, "INSERT INTO Sites VALUES ($id, $t, $n)", ("$id", siteA), ("$t", TenantA), ("$n", "Rotterdam plant"));
        Exec(db, "INSERT INTO Sites VALUES ($id, $t, $n)", ("$id", siteB), ("$t", TenantB), ("$n", "Other tenant's site"));

        (string Id, Guid Tenant, Guid Site, string Number, string Title, string Status, string Created, string Due)[] orders =
        [
            ("11111111-0000-0000-0000-000000000001", TenantA, siteA, "WO-1001", "Replace pump seal", "Open", "2026-03-01 09:30:00", "2026-03-05"),
            ("11111111-0000-0000-0000-000000000002", TenantA, siteA, "WO-1002", "Annual boiler inspection", "Completed", "2026-02-10 07:15:00", "2026-02-20"),
            ("11111111-0000-0000-0000-000000000003", TenantA, siteA, "WO-1003", "Lubricate conveyor bearings", "Open", "2026-03-03 13:00:00", "2026-03-04"),
            ("22222222-0000-0000-0000-000000000001", TenantB, siteB, "WO-9001", "Not visible to the demo tenant", "Open", "2026-03-01 10:00:00", "2026-03-08"),
        ];
        foreach (var o in orders)
        {
            Exec(db, "INSERT INTO WorkOrders VALUES ($id, $t, $s, $n, $title, $st, $c, $d)",
                ("$id", o.Id), ("$t", o.Tenant), ("$s", o.Site), ("$n", o.Number), ("$title", o.Title),
                ("$st", o.Status), ("$c", o.Created), ("$d", o.Due));
        }

        (string Order, Guid Tenant, int No, string Description, double Quantity, double UnitPrice)[] lines =
        [
            ("11111111-0000-0000-0000-000000000001", TenantA, 1, "Mechanical seal kit", 1, 145.00),
            ("11111111-0000-0000-0000-000000000001", TenantA, 2, "Labour (hours)", 2.5, 68.00),
            ("11111111-0000-0000-0000-000000000002", TenantA, 1, "Inspection", 1, 220.00),
            ("11111111-0000-0000-0000-000000000003", TenantA, 1, "Grease cartridge", 4, 9.50),
            ("22222222-0000-0000-0000-000000000001", TenantB, 1, "Not yours", 1, 1.00),
        ];
        foreach (var l in lines)
        {
            Exec(db, "INSERT INTO WorkOrderLines VALUES ($o, $t, $no, $d, $q, $p)",
                ("$o", l.Order), ("$t", l.Tenant), ("$no", l.No), ("$d", l.Description), ("$q", l.Quantity), ("$p", l.UnitPrice));
        }

        tx.Commit();
    }

    private static void Exec(SqliteConnection db, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            // Guids as lowercase text, the form SqlDialect.Sqlite binds them in.
            command.Parameters.AddWithValue(name, value is Guid g ? g.ToString("D") : value);
        }

        command.ExecuteNonQuery();
    }
}
