using NPoco;
using Umbraco.Cms.Infrastructure.Persistence.DatabaseAnnotations;

namespace ContentLock.Models.Database;

// ContentLocks maps only the original columns, so manual locking keeps working while the Auto Lock migration is pending
[TableName(ContentLocks.TableName)]
[PrimaryKey("ContentKey", AutoIncrement = false)]
[ExplicitColumns]
public class AutoLockRow
{
    [Column("ContentKey")]
    [PrimaryKeyColumn(AutoIncrement = false)]
    [NullSetting(NullSetting = NullSettings.NotNull)]
    public Guid ContentKey { get; set; }

    [Column("UserKey")]
    [NullSetting(NullSetting = NullSettings.NotNull)]
    public Guid UserKey { get; set; }

    [Column("LockedAtDate")]
    [NullSetting(NullSetting = NullSettings.NotNull)]
    public DateTime LockedAtDate { get; set; }

    [Column("IsAutoLock")]
    [NullSetting(NullSetting = NullSettings.NotNull)]
    [Constraint(Default = 0)]
    public bool IsAutoLock { get; set; }

    [Column("AutoLockConnectionId")]
    [NullSetting(NullSetting = NullSettings.Null)]
    [Length(128)]
    public string? AutoLockConnectionId { get; set; }

    [Column("AutoLockLastActivity")]
    [NullSetting(NullSetting = NullSettings.Null)]
    public DateTime? AutoLockLastActivity { get; set; }
}
