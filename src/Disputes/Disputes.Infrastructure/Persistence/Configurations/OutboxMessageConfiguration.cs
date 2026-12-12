using DisputePortal.Disputes.Infrastructure.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace DisputePortal.Disputes.Infrastructure.Persistence.Configurations;

/// <summary>
/// Maps only the columns the application writes. The table itself, with the relay's delivery columns, is created in
/// SQL (<see cref="Sql.OutboxSql"/>), so EF Core never asks the database for values back and the application's role
/// needs no right to read the outbox.
/// </summary>
internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("outbox_messages", table => table.ExcludeFromMigrations());
        builder.HasKey(m => m.Id);
        builder.Property(m => m.Id).ValueGeneratedNever();
        builder.Property(m => m.Topic).IsRequired();
        builder.Property(m => m.MessageKey).IsRequired();
        builder.Property(m => m.MessageType).IsRequired();
        builder.Property(m => m.Payload).IsRequired().HasColumnType("jsonb");
    }
}
