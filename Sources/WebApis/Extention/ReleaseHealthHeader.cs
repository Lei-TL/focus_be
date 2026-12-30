namespace WebApis.Extention;

internal sealed class ReleaseHealthHeader(IConfiguration configuration) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        var sha = configuration["RENDER_GIT_COMMIT"];
        if (sha is { Length: 40 } && sha.All(char.IsAsciiHexDigit))
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (HttpMethods.IsGet(context.Request.Method) && context.Request.Path == "/health")
                    context.Response.Headers["X-Focus-Revision"] = sha;
                await nextMiddleware();
            });
        }

        next(app);
    };
}
