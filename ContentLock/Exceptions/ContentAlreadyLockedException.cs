namespace ContentLock.Exceptions;

public class ContentAlreadyLockedException(Guid contentKey) : ContentLockException($"Content {contentKey} is already locked by another user");
