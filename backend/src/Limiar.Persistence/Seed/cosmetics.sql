-- Catálogo da loja (02 §4): 20 itens à venda e 2 aposentados (Dragão e Fênix, `active = false` na RedesignCatalog). Idempotente: o preço/nome/raridade do catálogo seguem este arquivo,
-- mas `active` e a posse dos usuários nunca são tocados. Aplicado pelas migrações ShopSeed, NewCardBacks e
-- RedesignCatalog (recurso embutido). Mudou este arquivo depois de publicado? Crie outra migração que o aplique de novo.
INSERT INTO cosmetics (sku, type, name, rarity, price) VALUES
  ('theme_graphite', 'table_theme', 'Grafite', 'free', 0),
  ('theme_night_neon', 'table_theme', 'Néon Noturno', 'rare', 6000),
  ('theme_copper', 'table_theme', 'Cobre & Carvão', 'epic', 15000),
  ('theme_aurora', 'table_theme', 'Aurora Austral', 'legendary', 35000),
  ('back_plain', 'card_back', 'Liso', 'free', 0),
  ('back_diamonds', 'card_back', 'Losangos', 'common', 2500),
  ('back_waves', 'card_back', 'Maré', 'common', 2500),
  ('back_constellation', 'card_back', 'Constelação', 'rare', 6000),
  ('back_eclipse', 'card_back', 'Eclipse', 'rare', 6000),
  ('back_stained_glass', 'card_back', 'Vitral', 'epic', 15000),
  ('back_portal', 'card_back', 'Portal', 'epic', 15000),
  ('back_matte_gold', 'card_back', 'Ouro Fosco', 'legendary', 35000),
  ('avatar_fox', 'avatar', 'Raposa', 'free', 0),
  ('avatar_owl', 'avatar', 'Coruja', 'free', 0),
  ('avatar_cat', 'avatar', 'Gato de Óculos', 'common', 2500),
  ('avatar_robot', 'avatar', 'Autômato', 'common', 2500),
  ('avatar_wolf', 'avatar', 'Lobo', 'rare', 6000),
  ('avatar_dragon', 'avatar', 'Dragão de Papel', 'epic', 15000),
  ('avatar_astronaut', 'avatar', 'Astronauta', 'epic', 15000),
  ('avatar_phoenix', 'avatar', 'Fênix', 'legendary', 35000),
  ('theme_jade', 'table_theme', 'Jade', 'common', 2500),
  ('theme_spring', 'table_theme', 'Nascente', 'rare', 6000)
ON CONFLICT (sku) DO UPDATE SET type = EXCLUDED.type, name = EXCLUDED.name, rarity = EXCLUDED.rarity, price = EXCLUDED.price;
