import { Signal, computed, resource } from '@angular/core';

/** A file being loaded: its value (undefined while loading or after an error) and its error. */
export interface Loaded<T> {
  value: Signal<T | undefined>;
  error: Signal<unknown>;
}

/**
 * `resource()` with a value that never throws: Angular's `value()` throws in the error state, and every page wants
 * "value or nothing" plus the error to tell "not enough data yet" from "could not load".
 */
export function load<T>(loader: () => Promise<T>): Loaded<T> {
  return wrap(resource({ loader }));
}

/** As `load`, reloading when `params` changes (a route key). */
export function loadBy<P, T>(params: () => P, loader: (p: P) => Promise<T>): Loaded<T> {
  return wrap(resource({ params, loader: ({ params: p }) => loader(p as P) }));
}

function wrap<T>(r: ReturnType<typeof resource<T, unknown>>): Loaded<T> {
  return { value: computed(() => (r.hasValue() ? r.value() : undefined)), error: r.error };
}
