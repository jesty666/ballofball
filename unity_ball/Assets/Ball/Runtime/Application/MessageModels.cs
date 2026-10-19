using System;
namespace Ball.Runtime
{
    [Serializable] public sealed class GuestMessageDto
    {public string id,authorId,authorName,username,content;public long createdAt;public int likes;public bool isLiked,canDelete;}
    [Serializable] public sealed class GuestMessagesDto
    {public int total,offset,limit;public GuestMessageDto[] messages;}
    [Serializable] public sealed class MessageResultDto {public bool ok;}
}
