namespace MiniBank.Web.Services
{
    public sealed class InstallPromptService
    {
        public event Func<Task>? ShowRequested;

        public async Task RequestShowAsync()
        {
            var handlers = ShowRequested;
            if (handlers is null) return;

            foreach (var handler in handlers.GetInvocationList().Cast<Func<Task>>())
            {
                try
                {
                    await handler();
                }
                catch
                {
                    // A failed handler must not break the caller.
                }
            }
        }
    }
}
