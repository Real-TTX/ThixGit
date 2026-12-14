using ThixGit.Core.Git;
using ThixGit.Core.Models;

namespace ThixGit.Core.Business;

/// <summary>STUB – see docs/API.md; the engine agent implements it.</summary>
public static class CredentialService
{
    public static Task<string?> AnswerAsync(string prompt, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public static Func<CredentialPrompt, Task<string?>>? PromptRequested { get; set; }
}
