// The connections that the user saved. Nothing here uses VS Code: it gives the two stores.

export interface Connection {
  id: string;
  name: string;
  host: string;
  port: number;
  database: string;
  user: string;
  sslMode: string;
  auth: 'password' | 'entra';
}

export const sslModes = ['Prefer', 'Require', 'VerifyCA', 'VerifyFull', 'Disable'];

interface Settings {
  get<T>(key: string): T | undefined;
  update(key: string, value: unknown): PromiseLike<void>;
}

interface Secrets {
  get(key: string): PromiseLike<string | undefined>;
  store(key: string, value: string): PromiseLike<void>;
  delete(key: string): PromiseLike<void>;
}

const quote = (value: string | number) => `"${String(value).replaceAll('"', '""')}"`;

/** Without the password, which has its own way to pgdt. In quotes, a value cannot add a keyword. */
export const toConnectionString = ({ host, port, database, user, sslMode }: Connection): string =>
  `Host=${quote(host)};Port=${quote(port)};Database=${quote(database)};Username=${quote(user)};SSL Mode=${quote(sslMode)}`;

/** The settings have everything except the passwords, which are in the safe of the system. */
export class Connections {
  /** Those that the user did not want to save. They go with the window. */
  private readonly passwords = new Map<string, string>();

  constructor(private readonly settings: Settings, private readonly secrets: Secrets, private readonly changed: () => void = () => {}) {}

  get all(): Connection[] {
    return [...this.settings.get<Connection[]>('connections') ?? []].sort((a, b) => a.name.localeCompare(b.name));
  }

  find = (id: string) => this.all.find(connection => connection.id === id);

  /** The one that a publish profile or a comparison names. */
  named = (name: string) => this.all.find(connection => connection.name === name);

  async save(connection: Connection): Promise<void> {
    const old = this.find(connection.id);
    await this.settings.update('connections', [...this.all.filter(({ id }) => id !== connection.id), connection]);
    if (old !== undefined && (old.host !== connection.host || old.port !== connection.port || old.user !== connection.user)) {
      // The password was for another server or another user: it must not go to this one.
      await this.forget(connection.id);
    }

    this.changed();
  }

  async delete(id: string): Promise<void> {
    await this.settings.update('connections', this.all.filter(connection => connection.id !== id));
    await this.forget(id);
    this.changed();
  }

  password = async (id: string): Promise<string | undefined> => this.passwords.get(id) ?? await this.secrets.get(key(id));

  async setPassword(id: string, password: string, isSaved: boolean): Promise<void> {
    if (isSaved) {
      await this.secrets.store(key(id), password);
    } else {
      this.passwords.set(id, password);
    }
  }

  private async forget(id: string): Promise<void> {
    this.passwords.delete(id);
    await this.secrets.delete(key(id));
  }
}

const key = (id: string) => `pgdt.connection.${id}`;
