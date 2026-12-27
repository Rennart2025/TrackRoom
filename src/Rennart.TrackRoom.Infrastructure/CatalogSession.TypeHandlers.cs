using System.Data;
using System.Globalization;
using Dapper;

namespace Rennart.TrackRoom.Infrastructure;

public sealed partial class CatalogSession
{
    static CatalogSession()
    {
        SqlMapper.AddTypeHandler(new GuidTypeHandler());
        SqlMapper.AddTypeHandler(new NullableGuidTypeHandler());
        SqlMapper.AddTypeHandler(new DateTimeOffsetTypeHandler());
        SqlMapper.AddTypeHandler(new NullableDateTimeOffsetTypeHandler());
        SqlMapper.AddTypeHandler(new BooleanTypeHandler());
    }

    private sealed class GuidTypeHandler : SqlMapper.TypeHandler<Guid>
    {
        public override Guid Parse(object value) => value switch
        {
            Guid guid => guid,
            string text => Guid.Parse(text),
            byte[] bytes when bytes.Length == 16 => new Guid(bytes),
            _ => new Guid(Convert.ToString(value, CultureInfo.InvariantCulture)!)
        };
        public override void SetValue(IDbDataParameter parameter, Guid value) => parameter.Value = value.ToString("D");
    }

    private sealed class NullableGuidTypeHandler : SqlMapper.TypeHandler<Guid?>
    {
        public override Guid? Parse(object value) => value is null or DBNull ? null : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
        public override void SetValue(IDbDataParameter parameter, Guid? value) => parameter.Value = value.HasValue ? value.Value.ToString("D") : DBNull.Value;
    }

    private sealed class DateTimeOffsetTypeHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override DateTimeOffset Parse(object value) => value switch
        {
            DateTimeOffset date => date,
            DateTime date => new DateTimeOffset(date),
            _ => DateTimeOffset.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
        };
        public override void SetValue(IDbDataParameter parameter, DateTimeOffset value) => parameter.Value = value.ToString("O", CultureInfo.InvariantCulture);
    }

    private sealed class NullableDateTimeOffsetTypeHandler : SqlMapper.TypeHandler<DateTimeOffset?>
    {
        public override DateTimeOffset? Parse(object value) => value is null or DBNull ? null : DateTimeOffset.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        public override void SetValue(IDbDataParameter parameter, DateTimeOffset? value) => parameter.Value = value.HasValue ? value.Value.ToString("O", CultureInfo.InvariantCulture) : DBNull.Value;
    }

    private sealed class BooleanTypeHandler : SqlMapper.TypeHandler<bool>
    {
        public override bool Parse(object value) => value switch
        {
            bool boolean => boolean,
            string text => text == "1" || bool.Parse(text),
            _ => Convert.ToInt64(value, CultureInfo.InvariantCulture) != 0
        };
        public override void SetValue(IDbDataParameter parameter, bool value) => parameter.Value = value ? 1 : 0;
    }
}
