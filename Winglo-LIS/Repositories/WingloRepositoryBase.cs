using Microsoft.Extensions.Options;
using MySqlConnector;
using WingloLIS.Configuration;

namespace WingloLIS.Repositories;

public abstract class WingloRepositoryBase
{
    private readonly WingloOptions options;

    protected WingloRepositoryBase(IOptions<WingloOptions> options)
    {
        this.options = options.Value;
    }

    protected MySqlConnection CreateConnection()
    {
        if (string.IsNullOrWhiteSpace(options.MySqlConnectionString))
        {
            throw new InvalidOperationException("Winglo:MySqlConnectionString is required.");
        }

        return new MySqlConnection(options.MySqlConnectionString);
    }
}
