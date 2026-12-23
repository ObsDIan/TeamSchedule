namespace TeamSchedule.Models;

public class ErrorViewModel
{
    public string Icon { get; init; } = "bi-exclamation-triangle";

    public required string Title { get; init; }

    public required string Message { get; init; }

    public string? RequestId { get; init; }
}
