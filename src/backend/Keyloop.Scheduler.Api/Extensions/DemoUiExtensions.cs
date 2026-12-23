namespace Keyloop.Scheduler.Api.Extensions;

public static class DemoUiExtensions
{
    /// <summary>
    /// Serves the React demo UI that "npm run build" (src/frontend) writes into wwwroot (spec 012). On in Development, off
    /// elsewhere unless <c>Demo:Ui</c> says otherwise. There is deliberately no fallback to index.html: the UI is one page,
    /// and an unknown URL must stay the problem+json 404 of spec 010.
    /// </summary>
    public static WebApplication UseDemoUi(this WebApplication app)
    {
        if (app.Configuration.GetValue("Demo:Ui", app.Environment.IsDevelopment()))
        {
            app.UseDefaultFiles(); // "/" -> "/index.html"
            app.UseStaticFiles();
        }

        return app;
    }
}
