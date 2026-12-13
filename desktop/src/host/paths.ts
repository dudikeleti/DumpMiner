/** A full path on Windows (C:\ or C:/) or elsewhere (/). The host checks again and refuses network paths. */
export const isFullPath = (path: string): boolean => /^[A-Za-z]:[\\/]/.test(path) || path.startsWith('/');
