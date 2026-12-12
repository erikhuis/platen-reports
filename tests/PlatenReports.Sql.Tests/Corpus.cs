namespace PlatenReports.Sql.Tests;

/// <summary>
/// One report, written once per dialect. Same aliases, same declared columns, different SQL
/// bodies — the dialect-neutrality proof runs both and compares the trees.
/// </summary>
internal static class Corpus
{
    private const string OrderColumns = """
        [ { "name": "id", "type": "guid" }, { "name": "tenantId", "type": "guid" },
          { "name": "number", "type": "string" }, { "name": "title", "type": "string" },
          { "name": "createdAt", "type": "date" }, { "name": "dueDate", "type": "date" },
          { "name": "cost", "type": "number" }, { "name": "isUrgent", "type": "bool" } ]
        """;

    private const string LineColumns = """
        [ { "name": "workOrderId", "type": "guid" }, { "name": "tenantId", "type": "guid" },
          { "name": "lineNo", "type": "number" }, { "name": "description", "type": "string" },
          { "name": "quantity", "type": "number" }, { "name": "amount", "type": "number" } ]
        """;

    public static string WorkOrderPrint(string dialect, string connection = "reporting")
    {
        var (orderSql, linesSql) = dialect switch
        {
            "sqlite" => (
                "SELECT Id AS id, TenantId AS tenantId, Number AS number, Title AS title, CreatedAt AS createdAt, "
                + "DueDate AS dueDate, Cost AS cost, IsUrgent AS isUrgent FROM WorkOrders "
                + "WHERE Id = {{workOrderId}} AND TenantId = {{__tenantId}}",
                "SELECT WorkOrderId AS workOrderId, TenantId AS tenantId, LineNo AS lineNo, Description AS description, "
                + "Quantity AS quantity, Amount AS amount FROM WorkOrderLines "
                + "WHERE WorkOrderId = {{workOrderId}} AND TenantId = {{__tenantId}} ORDER BY LineNo"),
            "postgres" => (
                "SELECT wo.\"Id\" AS \"id\", wo.\"TenantId\" AS \"tenantId\", wo.\"Number\" AS \"number\", "
                + "wo.\"Title\" AS \"title\", wo.\"CreatedAt\" AS \"createdAt\", wo.\"DueDate\" AS \"dueDate\", "
                + "wo.\"Cost\" AS \"cost\", wo.\"IsUrgent\" AS \"isUrgent\" FROM \"WorkOrders\" wo "
                + "WHERE wo.\"Id\" = {{workOrderId}} AND wo.\"TenantId\" = {{__tenantId}}",
                "SELECT l.\"WorkOrderId\" AS \"workOrderId\", l.\"TenantId\" AS \"tenantId\", l.\"LineNo\" AS \"lineNo\", "
                + "l.\"Description\" AS \"description\", l.\"Quantity\" AS \"quantity\", l.\"Amount\" AS \"amount\" "
                + "FROM \"WorkOrderLines\" l WHERE l.\"WorkOrderId\" = {{workOrderId}} AND l.\"TenantId\" = {{__tenantId}} "
                + "ORDER BY l.\"LineNo\""),
            _ => throw new ArgumentOutOfRangeException(nameof(dialect)),
        };

        return $$"""
        {
          "connection": "{{connection}}", "dialect": "{{dialect}}",
          "sets": [
            { "name": "workOrder", "cardinality": "single", "required": true, "tenantColumn": "tenantId",
              "sql": {{System.Text.Json.JsonSerializer.Serialize(orderSql)}}, "columns": {{OrderColumns}} },
            { "name": "lines", "parent": "workOrder", "parentKey": "id", "childKey": "workOrderId",
              "maxRows": 100, "tenantColumn": "tenantId",
              "sql": {{System.Text.Json.JsonSerializer.Serialize(linesSql)}}, "columns": {{LineColumns}} }
          ]
        }
        """;
    }
}
