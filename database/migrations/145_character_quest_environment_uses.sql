-- Per-placement quest / field env-object use receipts (reconnect-safe single-use for treasure and quest UseEnvObj).
CREATE TABLE game.character_quest_environment_uses (
    character_id uuid NOT NULL REFERENCES game.characters(character_id) ON DELETE CASCADE,
    quest_code text NOT NULL DEFAULT '' CHECK (quest_code ~ '^[A-Za-z0-9_]{0,64}$'),
    quest_uid bigint NOT NULL DEFAULT 0,
    step smallint NOT NULL DEFAULT 0 CHECK (step BETWEEN 0 AND 64),
    goal_index smallint NOT NULL DEFAULT 0 CHECK (goal_index BETWEEN 0 AND 5),
    map_id integer NOT NULL CHECK (map_id > 0),
    env_id integer NOT NULL CHECK (env_id > 0),
    unique_key integer NOT NULL,
    created_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (character_id, map_id, env_id, unique_key, quest_code, step, goal_index)
);

CREATE INDEX character_quest_environment_uses_map_idx
    ON game.character_quest_environment_uses (character_id, map_id);

GRANT SELECT, INSERT, UPDATE, DELETE ON game.character_quest_environment_uses TO aion_app;