declare namespace Cloudflare {
  interface Env {
    DB: D1Database;
    ADMIN_TOKEN: string;
    ALLOW_PLAIN: string;
    ALLOW_DEV_BUILDS: string;
    DEV_SEED: string;
    TEST_MIGRATIONS: import("cloudflare:test").D1Migration[];
  }
}
