using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using TeamSchedule.Data;

namespace TeamSchedule.Services;

public static class InviteCodeGenerator
{
    private const string Chars = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";

    public static async Task<string> GenerateUniqueAsync(ApplicationDbContext context)
    {
        string code;
        do
        {
            code = RandomNumberGenerator.GetString(Chars, 6);
        } while (await context.Teams.AnyAsync(t => t.InviteCode == code));

        return code;
    }
}
