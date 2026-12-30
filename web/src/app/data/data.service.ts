import { Injectable } from '@angular/core';
import type { ItemFile, Items, MapFile, Meta, MonsterFile, Monsters, Training } from './contract';

/** Thrown when a file isn't there: for a map, monster or item that means "not enough data yet". */
export class NotFoundError extends Error {
  constructor(readonly path: string) {
    super(`Not found: ${path}`);
  }
}

/** No data files at all (a new pool before its first upload): the error is a {@link NotFoundError}. */
export function nothingYet(error: unknown): boolean {
  return error instanceof NotFoundError;
}

/** What a page says when the pool has no data files yet. */
export const NOTHING_YET = 'Nobody has shared anything yet. Numbers appear the day after the first player shares.';

/** Where the files live. One place, so a test or another host can point elsewhere. */
export const DATA_ROOT = '/data/v1/';

/**
 * Reads the static data files (CONTRACT §4). Each file is fetched once per page load and kept in memory; the
 * browser and CDN cache them for longer. Plain `fetch`, no HttpClient: smaller bundle, nothing else needed.
 */
@Injectable({ providedIn: 'root' })
export class DataService {
  private readonly cache = new Map<string, Promise<unknown>>();

  meta(): Promise<Meta> {
    return this.get('meta.json');
  }

  training(): Promise<Training> {
    return this.get('training.json');
  }

  map(key: string): Promise<MapFile> {
    return this.get(`maps/${safe(key)}.json`);
  }

  monsters(): Promise<Monsters> {
    return this.get('monsters.json');
  }

  monster(key: string): Promise<MonsterFile> {
    return this.get(`monsters/${safe(key)}.json`);
  }

  items(): Promise<Items> {
    return this.get('items.json');
  }

  item(key: string): Promise<ItemFile> {
    return this.get(`items/${safe(key)}.json`);
  }

  private get<T>(path: string): Promise<T> {
    let hit = this.cache.get(path);
    if (!hit) {
      hit = fetch(DATA_ROOT + path).then((res) => {
        if (res.status === 404) throw new NotFoundError(path);
        if (!res.ok) throw new Error(`${res.status} ${res.statusText}: ${path}`);
        // A host with a single-page fallback answers a missing file with index.html and 200.
        if (!(res.headers.get('content-type') ?? '').includes('json')) throw new NotFoundError(path);
        return res.json();
      });
      // A failed fetch is not kept, so the next visit tries again.
      hit.catch(() => this.cache.delete(path));
      this.cache.set(path, hit);
    }
    return hit as Promise<T>;
  }
}

/** Keys are a–z, 0–9 and '-' (CONTRACT §0); anything else can't name a file. */
function safe(key: string): string {
  return /^[a-z0-9-]+$/.test(key) ? key : '-invalid-';
}
