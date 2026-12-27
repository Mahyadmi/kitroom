CREATE TABLE users (
    id            int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    email         text NOT NULL CHECK (email = lower(email)),
    name          text NOT NULL CHECK (length(name) BETWEEN 1 AND 80),
    job           text NOT NULL,
    team          text NOT NULL,
    role          text NOT NULL CHECK (role IN ('staff', 'manager', 'it')),
    manager_id    int REFERENCES users,
    start_date    date NOT NULL,
    leave_date    date,
    active        boolean NOT NULL DEFAULT true,
    password_hash text,
    must_change   boolean NOT NULL DEFAULT false,
    -- Changing the stamp signs the person out everywhere.
    stamp         uuid NOT NULL DEFAULT gen_random_uuid(),
    failed_logins int NOT NULL DEFAULT 0,
    locked_until  timestamptz,
    CONSTRAINT users_email_key UNIQUE (email),
    CHECK (manager_id <> id)
);
CREATE INDEX users_manager ON users (manager_id);

-- Things people can ask for: equipment types and systems.
CREATE TABLE items (
    id        int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name      text NOT NULL,
    kind      text NOT NULL CHECK (kind IN ('equipment', 'access')),
    min_stock int NOT NULL DEFAULT 0 CHECK (min_stock >= 0),
    CONSTRAINT items_name_key UNIQUE (name)
);

CREATE SEQUENCE asset_tag START 1001;
CREATE TABLE assets (
    id       int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    tag      text NOT NULL UNIQUE DEFAULT 'LF-' || nextval('asset_tag'),
    item_id  int NOT NULL REFERENCES items,
    model    text NOT NULL,
    serial   text NOT NULL,
    status   text NOT NULL DEFAULT 'stock' CHECK (status IN ('stock', 'assigned', 'repair', 'retired')),
    owner_id int REFERENCES users,
    due_back date,
    cost     numeric(10, 2) NOT NULL DEFAULT 0 CHECK (cost >= 0),
    bought   date NOT NULL DEFAULT current_date,
    warranty date NOT NULL,
    -- An asset has an owner exactly when it is assigned.
    CHECK ((status = 'assigned') = (owner_id IS NOT NULL)),
    CHECK (due_back IS NULL OR status = 'assigned')
);
CREATE UNIQUE INDEX assets_serial_key ON assets (lower(serial));
CREATE INDEX assets_owner ON assets (owner_id);
CREATE INDEX assets_status ON assets (item_id, status);

CREATE TABLE requests (
    id         int GENERATED ALWAYS AS IDENTITY (START WITH 1001) PRIMARY KEY,
    user_id    int NOT NULL REFERENCES users,
    created_by int NOT NULL REFERENCES users,
    item_id    int NOT NULL REFERENCES items,
    reason     text NOT NULL,
    status     text NOT NULL CHECK (status IN ('manager', 'it', 'done', 'declined', 'cancelled')),
    note       text NOT NULL DEFAULT '',
    asset_id   int REFERENCES assets,
    created_at timestamptz NOT NULL DEFAULT now(),
    decided_at timestamptz,
    closed_at  timestamptz
);
CREATE INDEX requests_status ON requests (status);
CREATE INDEX requests_user ON requests (user_id);

CREATE TABLE comments (
    id         int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    request_id int NOT NULL REFERENCES requests ON DELETE CASCADE,
    user_id    int NOT NULL REFERENCES users,
    body       text NOT NULL,
    at         timestamptz NOT NULL DEFAULT now()
);
CREATE INDEX comments_request ON comments (request_id);

CREATE TABLE access_grants (
    user_id int NOT NULL REFERENCES users,
    item_id int NOT NULL REFERENCES items,
    at      timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (user_id, item_id)
);

-- Starter and leaver checklists.
CREATE TABLE tasks (
    id       int GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    user_id  int NOT NULL REFERENCES users,
    title    text NOT NULL,
    side     text NOT NULL CHECK (side IN ('it', 'manager')),
    action   text NOT NULL DEFAULT '' CHECK (action IN ('', 'assign', 'disable', 'remove')),
    item_id  int REFERENCES items,
    done_at  timestamptz,
    CHECK (action NOT IN ('assign', 'remove') OR item_id IS NOT NULL)
);
CREATE INDEX tasks_user ON tasks (user_id);

-- Audit trail. The app only ever inserts here.
CREATE TABLE events (
    id         bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    at         timestamptz NOT NULL DEFAULT now(),
    actor_id   int REFERENCES users,
    asset_id   int REFERENCES assets,
    user_id    int REFERENCES users,
    request_id int REFERENCES requests,
    text       text NOT NULL
);
CREATE INDEX events_asset ON events (asset_id);
CREATE INDEX events_request ON events (request_id);

-- Cookie encryption keys, so a restart does not sign everyone out.
CREATE TABLE data_keys (id int GENERATED ALWAYS AS IDENTITY PRIMARY KEY, xml text NOT NULL);
