using System;
using System.Collections.Generic;
using Jellyfin.Plugin.RecoPlus.Api;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Routing;
using Xunit;

namespace RecoPlus.Tests;

/// <summary>
/// Corps de requête d'un compte : annoncé trop grand → 413 avant lecture ; illisible à la lecture (navigateur fermé pendant
/// l'envoi, corps plus grand que la limite) → son propre code, pas une erreur 500 dans le journal de l'administrateur
/// (intégration du 7 décembre 2026 : « Unexpected end of request content » sur RecoPlus/Impressions).
/// </summary>
public class MaxBodyTests
{
    private static ActionContext Action(long? length = null)
    {
        var http = new DefaultHttpContext();
        http.Request.ContentLength = length;
        return new ActionContext(http, new RouteData(), new ActionDescriptor());
    }

    [Fact]
    public void AnnouncedTooLargeIsRefusedBeforeReading()
    {
        var ctx = new ResourceExecutingContext(Action(70_000), new List<IFilterMetadata>(), new List<IValueProviderFactory>());
        new MaxBodyAttribute(64 * 1024).OnResourceExecuting(ctx);
        Assert.Equal(StatusCodes.Status413PayloadTooLarge, Assert.IsType<StatusCodeResult>(ctx.Result).StatusCode);
    }

    [Fact]
    public void UnreadableBodyAnswersItsOwnStatusInsteadOfAnError()
    {
        foreach (var status in new[] { StatusCodes.Status400BadRequest, StatusCodes.Status413PayloadTooLarge })
        {
            var ctx = new ResourceExecutedContext(Action(), new List<IFilterMetadata>())
            {
                Exception = new BadHttpRequestException("Unexpected end of request content.", status),
            };
            new MaxBodyAttribute(64 * 1024).OnResourceExecuted(ctx);
            Assert.True(ctx.ExceptionHandled);
            Assert.Equal(status, Assert.IsType<StatusCodeResult>(ctx.Result).StatusCode);
        }
    }

    [Fact]
    public void OtherErrorsStayErrors()
    {
        var ctx = new ResourceExecutedContext(Action(), new List<IFilterMetadata>()) { Exception = new InvalidOperationException("bug") };
        new MaxBodyAttribute(64 * 1024).OnResourceExecuted(ctx);
        Assert.False(ctx.ExceptionHandled);
        Assert.Null(ctx.Result);
    }
}
