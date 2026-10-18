using Ball.Network;

namespace Ball.RoomServer;

public static class RoomVoiceEndpoints
{
    public static void MapRoomVoice(this WebApplication app)
    {
        var uploads=new SemaphoreSlim(8);
        static string Token(HttpContext context)
        {
            string value=context.Request.Headers.Authorization.ToString();
            return value.StartsWith("Bearer ",StringComparison.Ordinal)&&value.Length==71?value[7..]:string.Empty;
        }
        static IResult Failure(Exception error)=>error is VoiceRequestException voice?Results.Json(new{code=voice.Message},statusCode:voice.Status):
            Results.Json(new{code="voice_unavailable"},statusCode:503);
        app.MapPost("/rooms/{id}/voice",async Task<IResult>(string id,HttpContext context,RoomRegistry registry)=>
        {
            context.Response.Headers.CacheControl="no-store";
            if(!await uploads.WaitAsync(0,context.RequestAborted))return Results.StatusCode(429);
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);deadline.CancelAfter(8000);
            try
            {
                var room=registry.Find(id);if(room is null)return Results.NotFound();
                string token=Token(context);if(token.Length==0)return Results.Unauthorized();
                await room.AuthorizeVoiceAsync(token,true,deadline.Token);
                if(context.Request.ContentLength>VoiceClipFormat.MaxBytes)return Results.StatusCode(413);
                using var buffer=new MemoryStream();var part=new byte[4096];int read;
                while((read=await context.Request.Body.ReadAsync(part.AsMemory(),deadline.Token))>0)
                {if(buffer.Length+read>VoiceClipFormat.MaxBytes)return Results.StatusCode(413);buffer.Write(part,0,read);}
                string request=context.Request.Headers["X-Ball-Voice-Id"].ToString();
                string lease=context.Request.Headers["X-Ball-Voice-Lease"].ToString();
                return Results.Ok(await room.UploadVoiceAsync(token,request,buffer.ToArray(),deadline.Token,lease));
            }
            catch(Exception error) when(error is VoiceRequestException or IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException)
            {return Failure(error);}
            finally{uploads.Release();}
        });
        app.MapGet("/rooms/{id}/voice/{clipId}",async Task<IResult>(string id,string clipId,HttpContext context,RoomRegistry registry)=>
        {
            context.Response.Headers.CacheControl="no-store";
            var room=registry.Find(id);if(room is null)return Results.NotFound();
            string token=Token(context);if(token.Length==0)return Results.Unauthorized();
            try
            {
                var media=await room.ReadVoiceAsync(token,clipId,context.RequestAborted);
                return Results.Bytes(media.Bytes,"application/octet-stream");
            }
            catch(Exception error) when(error is VoiceRequestException or IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException)
            {return Failure(error);}
        });
        app.MapMethods("/rooms/{id}/voice/floor",new[]{"POST","DELETE"},async Task<IResult>(string id,HttpContext context,RoomRegistry registry)=>
        {
            context.Response.Headers.CacheControl="no-store";var room=registry.Find(id);if(room is null)return Results.NotFound();
            string token=Token(context);if(token.Length==0)return Results.Unauthorized();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);deadline.CancelAfter(4000);
            try{return Results.Ok(await room.ChangeVoiceFloorAsync(token,context.Request.Headers["X-Ball-Voice-Id"].ToString(),context.Request.Method=="DELETE",deadline.Token));}
            catch(Exception error) when(error is VoiceRequestException or IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException){return Failure(error);}
        });
    }
}
