using MySql.Data.MySqlClient;

namespace SevenPi.Dashboard.Services;

public sealed class DbConnectionFactory(DatabaseSettings settings)
{
    public MySqlConnection CreateAesConnection() => new(settings.AesDataStore);
    public MySqlConnection CreateCalendarConnection() => new(settings.Calendar);
    public MySqlConnection CreateSevenProcessConnection() => new(settings.SevenProcess);
}
