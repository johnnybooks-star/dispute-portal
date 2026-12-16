namespace DisputePortal.Disputes.Infrastructure.Persistence.Sql;

/// <summary>
/// The evidence table is append-only, like the timeline: the application's role may read it and add to it, and
/// triggers refuse any update, delete or truncation by anyone, the schema owner included.
/// </summary>
internal static class EvidenceSql
{
    public const string AppendOnly = """
        CREATE TRIGGER evidence_append_only
            BEFORE UPDATE OR DELETE ON disputes.evidence
            FOR EACH ROW EXECUTE FUNCTION disputes.reject_change();

        CREATE TRIGGER evidence_no_truncate
            BEFORE TRUNCATE ON disputes.evidence
            FOR EACH STATEMENT EXECUTE FUNCTION disputes.reject_change();

        GRANT SELECT, INSERT ON disputes.evidence TO disputes_app;
        """;
}
