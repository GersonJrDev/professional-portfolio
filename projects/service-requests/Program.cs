using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

SQLitePCL.Batteries_V2.Init();

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
builder.Services.AddSingleton(new RequestStore(builder.Configuration["DatabasePath"] ?? "requests.db"));
var app = builder.Build();
app.UseExceptionHandler();
app.Services.GetRequiredService<RequestStore>().Initialize();
app.MapOpenApi();

var requests = app.MapGroup("/requests");
requests.MapGet("/", (RequestStore store) => store.List());
requests.MapGet("/{id:long}", (long id, RequestStore store) =>
    store.Find(id) is { } request ? Results.Ok(request) : Results.NotFound());
requests.MapPost("/", (RequestInput input, RequestStore store) =>
{
    if (Validate(input) is { } error) return error;
    var request = store.Create(input);
    return Results.Created($"/requests/{request.Id}", request);
});
requests.MapPut("/{id:long}", (long id, RequestInput input, RequestStore store) =>
    Validate(input) ?? (store.Update(id, input) ? Results.NoContent() : Results.NotFound()));
requests.MapDelete("/{id:long}", (long id, RequestStore store) =>
    store.Delete(id) ? Results.NoContent() : Results.NotFound());
requests.MapPatch("/{id:long}/status", (long id, StatusInput input, RequestStore store) =>
    Validate(input) ?? (store.ChangeStatus(id, input.Status!.Value) switch
    {
        StatusChange.Applied => Results.NoContent(),
        StatusChange.Missing => Results.NotFound(),
        _ => Results.Problem(statusCode: 409, detail: "The requested status transition is unavailable.")
    }));
app.Run();

static IResult? Validate(object input)
{
    var failures = new List<ValidationResult>();
    if (Validator.TryValidateObject(input, new ValidationContext(input), failures, validateAllProperties: true))
        return null;

    var errors = failures.SelectMany(failure => failure.MemberNames.Select(member => (member, failure)))
        .GroupBy(item => item.member)
        .ToDictionary(group => group.Key, group => group.Select(item => item.failure.ErrorMessage!).ToArray());
    return Results.ValidationProblem(errors);
}

record RequestInput(
    [property: Required, StringLength(120)] string Title,
    [property: Required, StringLength(2000)] string Description);
record StatusInput([property: Required] RequestStatus? Status);
record ServiceRequest(long Id, string Title, string Description, RequestStatus Status);
enum RequestStatus { Open, InProgress, Resolved }
enum StatusChange { Applied, Missing, Conflict }

sealed class RequestStore(string databasePath)
{
    private readonly string connectionString = new SqliteConnectionStringBuilder { DataSource = databasePath }.ToString();

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public void Initialize() => Execute("""
        CREATE TABLE IF NOT EXISTS requests (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            title TEXT NOT NULL,
            description TEXT NOT NULL,
            status TEXT NOT NULL CHECK (status IN ('Open', 'InProgress', 'Resolved'))
        );
        """);

    public List<ServiceRequest> List() => Read("SELECT id, title, description, status FROM requests ORDER BY id");
    public ServiceRequest? Find(long id) =>
        Read("SELECT id, title, description, status FROM requests WHERE id = $id", ("$id", id)).SingleOrDefault();

    public ServiceRequest Create(RequestInput input) =>
        Read("""
            INSERT INTO requests (title, description, status) VALUES ($title, $description, 'Open')
            RETURNING id, title, description, status
            """, ("$title", input.Title.Trim()), ("$description", input.Description.Trim())).Single();

    public bool Update(long id, RequestInput input) =>
        Execute("UPDATE requests SET title = $title, description = $description WHERE id = $id",
            ("$id", id), ("$title", input.Title.Trim()), ("$description", input.Description.Trim())) > 0;

    public bool Delete(long id) => Execute("DELETE FROM requests WHERE id = $id", ("$id", id)) > 0;

    public StatusChange ChangeStatus(long id, RequestStatus target)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using var update = Command(connection, """
            UPDATE requests SET status = $target
            WHERE id = $id AND (
                status = $target OR (status = 'Open' AND $target = 'InProgress')
                OR (status = 'InProgress' AND $target = 'Resolved')
            )
            """, ("$id", id), ("$target", target.ToString()));
        update.Transaction = transaction;
        if (update.ExecuteNonQuery() > 0)
        {
            transaction.Commit();
            return StatusChange.Applied;
        }

        using var find = Command(connection, "SELECT 1 FROM requests WHERE id = $id", ("$id", id));
        find.Transaction = transaction;
        return find.ExecuteScalar() is null ? StatusChange.Missing : StatusChange.Conflict;
    }

    private int Execute(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private List<ServiceRequest> Read(string sql, params (string Name, object Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var requests = new List<ServiceRequest>();
        while (reader.Read())
            requests.Add(new(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                Enum.Parse<RequestStatus>(reader.GetString(3))));
        return requests;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }
}




