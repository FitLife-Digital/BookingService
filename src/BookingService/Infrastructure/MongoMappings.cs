using BookingService.Domain;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Conventions;
using MongoDB.Bson.Serialization.IdGenerators;
using MongoDB.Bson.Serialization.Serializers;

namespace BookingService.Infrastructure;

/// <summary>
/// Fortæller MongoDB-driveren, hvordan Booking gemmes, uden at domænet
/// skal kende til MongoDB (ingen [BsonId]-attributter i Domain-mappen).
/// </summary>
public static class MongoMappings
{
    private static readonly object Lock = new();
    private static bool _registered;

    public static void Register()
    {
        lock (Lock)
        {
            if (_registered) return;

            // camelCase-feltnavne (memberId, classStart ...) for alle typer i BookingService
            var conventions = new ConventionPack
            {
                new CamelCaseElementNameConvention(),
                new IgnoreExtraElementsConvention(true)
            };
            ConventionRegistry.Register("BookingService", conventions,
                type => type.Namespace?.StartsWith("BookingService") == true);

            BsonClassMap.RegisterClassMap<Booking>(cm =>
            {
                cm.AutoMap();

                // Id gemmes som ObjectId i databasen, men er en string i C#
                cm.MapIdMember(b => b.Id)
                    .SetIdGenerator(StringObjectIdGenerator.Instance)
                    .SetSerializer(new StringSerializer(BsonType.ObjectId));

                // Enums som tekst ("Active") i stedet for tal, så data kan læses i databasen
                cm.MapMember(b => b.Status)
                    .SetSerializer(new EnumSerializer<BookingStatus>(BsonType.String));
                cm.MapMember(b => b.CancellationReason)
                    .SetSerializer(new NullableSerializer<CancellationReason>(
                        new EnumSerializer<CancellationReason>(BsonType.String)));

                // Tidspunkter som rigtige datoer (UTC), så der kan sorteres og søges på dem
                cm.MapMember(b => b.ClassStart)
                    .SetSerializer(new DateTimeOffsetSerializer(BsonType.DateTime));
                cm.MapMember(b => b.CreatedAt)
                    .SetSerializer(new DateTimeOffsetSerializer(BsonType.DateTime));
                cm.MapMember(b => b.CancelledAt)
                    .SetSerializer(new NullableSerializer<DateTimeOffset>(
                        new DateTimeOffsetSerializer(BsonType.DateTime)));
            });

            _registered = true;
        }
    }
}
