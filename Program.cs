using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;



var builder = WebApplication.CreateBuilder(args);
builder.Services.AddEndpointsApiExplorer();
var app = builder.Build();

// Exception handling middleware (should be before logging)
app.Use(async (context, next) =>
{
    try
    {
        await next.Invoke();
    }
    catch (Exception ex)
    {
        context.Response.StatusCode = 500;
        context.Response.ContentType = "application/json";
        var errorJson = "{ \"error\": \"Internal server error.\" }";
        await context.Response.WriteAsync(errorJson);

        // Log exception details to apilog.txt
        var logFilePath = "apilog.txt";
        var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'");
        var logLines = new List<string> {
                "",
                $"[{timestamp}] Exception: {ex.Message}",
                $"[{timestamp}] StackTrace: {ex.StackTrace}"
        };
        await File.AppendAllLinesAsync(logFilePath, logLines);
    }
});


// Token validation middleware
app.Use(async (context, next) =>
{
	// Example: Expect token in Authorization header as "Bearer <token>"
	var authHeader = context.Request.Headers["Authorization"].ToString();
	string? token = null;
	if (!string.IsNullOrWhiteSpace(authHeader) && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
	{
		token = authHeader.Substring("Bearer ".Length).Trim();
	}

	// Replace this with your real token validation logic
	bool isValidToken = !string.IsNullOrEmpty(token) && token == "VALID_TOKEN";

	if (!isValidToken)
	{
		context.Response.StatusCode = 401;
		context.Response.ContentType = "application/json";
		await context.Response.WriteAsync("{ \"error\": \"Invalid authorization\" }");
		return;
	}

	await next.Invoke();
});

// Logging middleware
app.Use(async (context, next) =>
{
	var logFilePath = "apilog.txt";
	var logLines = new List<string>();
	var timestamp = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'");
	logLines.Add($"[{timestamp}] Request: {context.Request.Method} {context.Request.Path}{context.Request.QueryString}");
	if (context.Request.ContentLength > 0 && context.Request.Body.CanRead)
	{
		context.Request.EnableBuffering();
		var reader = new StreamReader(context.Request.Body);
		var body = await reader.ReadToEndAsync();
		context.Request.Body.Position = 0;
		if (!string.IsNullOrWhiteSpace(body))
			logLines.Add($"[{timestamp}] Request Body: {body}");
	}

	// Capture response
	var originalBodyStream = context.Response.Body;
	using var responseBody = new MemoryStream();
	context.Response.Body = responseBody;

	bool exceptionThrown = false;
	try
	{
		await next.Invoke();
	}
	catch
	{
		exceptionThrown = true;
		// Let the exception middleware handle logging and response
		throw;
	}

	if (!exceptionThrown)
	{
		context.Response.Body.Seek(0, SeekOrigin.Begin);
		var responseText = await new StreamReader(context.Response.Body).ReadToEndAsync();
		context.Response.Body.Seek(0, SeekOrigin.Begin);
		logLines.Add($"[{timestamp}] Response Status: {context.Response.StatusCode}");
		if (!string.IsNullOrWhiteSpace(responseText))
			logLines.Add($"[{timestamp}] Response Body: {responseText}");

		await responseBody.CopyToAsync(originalBodyStream);
	}

	// Write log to file (append with breakline before each entry)
	var logEntry = new List<string> { "" }; // Add breakline
	logEntry.AddRange(logLines);
	await File.AppendAllLinesAsync(logFilePath, logEntry);
});

var records = new ConcurrentDictionary<int, Record>();

// Add two initial records on launch
records[1] = new Record {
	Id = 1,
	RecordName = "First Record",
	Content = "This is the first record.",
	ModifiedDate = DateTime.UtcNow
};
records[2] = new Record {
	Id = 2,
	RecordName = "Second Record",
	Content = "This is the second record.",
	ModifiedDate = DateTime.UtcNow
};

app.MapGet("/", () => "Welcome to the Record Management API!");

// Test endpoint to trigger exception
app.MapGet("/throw", (HttpContext ctx) => throw new Exception("Test exception"));

// GET all records with optional search
app.MapGet("/records", (string? search) => {
    if (string.IsNullOrWhiteSpace(search))
        return Results.Ok(records.Values);
    var filtered = records.Values.Where(r =>
        (r.RecordName?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false) ||
        (r.Content?.Contains(search, StringComparison.OrdinalIgnoreCase) ?? false)
    ).ToList();
    if (filtered.Count == 0)
        return Results.NotFound($"Record with search term '{search}' cannot be found");
    return Results.Ok(filtered);
});

// GET record by Id
app.MapGet("/records/{id:int}", (int id) =>
	records.TryGetValue(id, out var record)
		? Results.Ok(record)
		: Results.NotFound($"Record with ID {id} not found."));

// POST create record
app.MapPost("/records", (RecordDto dto) =>
{
	if (string.IsNullOrWhiteSpace(dto.RecordName))
		return Results.BadRequest("RecordName is required.");
	if (string.IsNullOrWhiteSpace(dto.Content))
		return Results.BadRequest("Content is required.");
	if (dto.RecordName.Length > 128)
		return Results.BadRequest("RecordName must be at most 128 characters.");
	if (dto.Content.Length > 2048)
		return Results.BadRequest("Content must be at most 2048 characters.");

	int newId = dto.Id;
	if (records.ContainsKey(dto.Id))
	{
		// Find the next available Id
		newId = 1;
		while (records.ContainsKey(newId))
			newId++;
	}
	var newRecord = new Record {
		Id = newId,
		RecordName = dto.RecordName,
		Content = dto.Content,
		ModifiedDate = DateTime.UtcNow
	};
	records[newId] = newRecord;
	return Results.Created($"/records/{newId}", newRecord);
});

// PUT update record
app.MapPut("/records/{id:int}", (int id, RecordDto dto) =>
{
	if (!records.ContainsKey(id))
		return Results.NotFound();
	if (string.IsNullOrWhiteSpace(dto.RecordName))
		return Results.BadRequest("RecordName is required.");
	if (string.IsNullOrWhiteSpace(dto.Content))
		return Results.BadRequest("Content is required.");
	if (dto.RecordName.Length > 128)
		return Results.BadRequest("RecordName must be at most 128 characters.");
	if (dto.Content.Length > 2048)
		return Results.BadRequest("Content must be at most 2048 characters.");

	var updated = new Record {
		Id = id,
		RecordName = dto.RecordName,
		Content = dto.Content,
		ModifiedDate = DateTime.UtcNow
	};
	records[id] = updated;
	return Results.Ok(updated);
});

// DELETE record
app.MapDelete("/records/{id:int}", (int id) =>
{
	if (records.Remove(id, out var removed))
		return Results.Ok(removed);
	return Results.NotFound();
});

app.Run();


public class Record
{
	public int Id { get; set; }
	public required string RecordName { get; set; }
	public required string Content { get; set; }
	public DateTime ModifiedDate { get; set; }
}

public class RecordDto
{
	public int Id { get; set; }
	public required string RecordName { get; set; }
	public required string Content { get; set; }
}