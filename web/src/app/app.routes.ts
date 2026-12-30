import { Routes } from '@angular/router';

/** Every page is its own lazy chunk; the first visit loads only the shell and the page it lands on. */
export const routes: Routes = [
  { path: '', title: 'Where should I train? · MapleTracker', loadComponent: () => import('./pages/training/training-page') },
  { path: 'training', redirectTo: '' },
  { path: 'route', title: 'How do I level fastest? · MapleTracker', loadComponent: () => import('./pages/route/route-page') },
  { path: 'maps/:key', loadComponent: () => import('./pages/map/map-page') },
  { path: 'monsters', title: 'Monsters · MapleTracker', loadComponent: () => import('./pages/monsters/monsters-page') },
  { path: 'monsters/:key', loadComponent: () => import('./pages/monsters/monster-page') },
  { path: 'items', title: 'Items · MapleTracker', loadComponent: () => import('./pages/items/items-page') },
  { path: 'items/:key', loadComponent: () => import('./pages/items/item-page') },
  { path: 'about', title: 'About the shared data · MapleTracker', loadComponent: () => import('./pages/about/about-page') },
  { path: '**', title: 'Page not found · MapleTracker', loadComponent: () => import('./pages/not-found-page') },
];
