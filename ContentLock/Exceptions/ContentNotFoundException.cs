namespace ContentLock.Exceptions;

public class ContentNotFoundException(Guid contentKey) : ContentLockException($"No document exists with key {contentKey}");
