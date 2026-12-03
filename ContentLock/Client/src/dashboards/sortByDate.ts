export function sortByDate<T extends { id: string }>(items: Array<T>, desc: boolean, dateOf: (id: string) => string | undefined): Array<T> {
    const time = (item: T) => Date.parse(dateOf(item.id) ?? '') || 0;
    return [...items].sort((a, b) => desc ? time(b) - time(a) : time(a) - time(b));
}
