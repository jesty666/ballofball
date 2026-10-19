using System.Text.Json;
namespace Ball.RoomServer;
public static class RoomChatEndpoints
{
    private sealed record SendBody(string Text,string RequestId);
    public static void MapRoomChat(this WebApplication app)
    {
        app.MapMethods("/rooms/{id}/chat",new[]{"GET","POST"},async Task<IResult>(string id,HttpContext context,RoomRegistry registry)=>
        {
            context.Response.Headers.CacheControl="no-store";
            var room=registry.Find(id);if(room is null)return Results.NotFound();
            string header=context.Request.Headers.Authorization.ToString();
            if(!header.StartsWith("Bearer ",StringComparison.Ordinal)||header.Length!=71)return Results.Unauthorized();
            using var deadline=CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);deadline.CancelAfter(4000);
            try
            {
                string? text=null,requestId=null;long? after=null;
                if(context.Request.Method=="POST")
                {
                    if(context.Request.ContentLength>2048)return Results.StatusCode(413);
                    using var body=new MemoryStream();var chunk=new byte[512];int count;
                    while((count=await context.Request.Body.ReadAsync(chunk,deadline.Token))>0)
                    {if(body.Length+count>2048)return Results.StatusCode(413);body.Write(chunk,0,count);}
                    var value=JsonSerializer.Deserialize<SendBody>(body.ToArray(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    if(value?.Text is null||value.RequestId is null)return Results.BadRequest();text=value.Text;requestId=value.RequestId;
                }
                else if(context.Request.Query.TryGetValue("after",out var value))
                {if(!long.TryParse(value,out long cursor)||cursor<0)return Results.BadRequest();after=cursor;}
                return Results.Ok(await room.WatchChatAsync(header[7..],text,requestId,after,deadline.Token));
            }
            catch(VoiceRequestException error){return Results.Json(new{code=error.Message},statusCode:error.Status);}
            catch(JsonException){return Results.BadRequest();}
            catch(Exception error) when(error is IOException or OperationCanceledException or System.Threading.Channels.ChannelClosedException)
            {return Results.Json(new{code="chat_unavailable"},statusCode:503);}
        });
    }
}
